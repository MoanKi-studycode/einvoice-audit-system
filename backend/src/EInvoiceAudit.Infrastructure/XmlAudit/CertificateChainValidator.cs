using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public interface ICertificateChainValidator
{
    AuditCheckResult Validate(
        X509Certificate2? signerCertificate,
        IReadOnlyCollection<X509Certificate2> embeddedCertificates,
        DateTimeOffset? signingTimeUtc);
}

public sealed class CertificateChainValidator : ICertificateChainValidator
{
    public const string OfflineErrorCode = "CA_UNVERIFIED_OFFLINE";
    public const string UnknownIssuerErrorCode = "CA_UNKNOWN_ISSUER";
    public const string InvalidErrorCode = "CA_CHAIN_INVALID";
    public const string RevokedErrorCode = "CA_CERT_REVOKED";
    public const string RevokedAfterSigningErrorCode = "CA_CERT_REVOKED_AFTER_SIGNING";
    public const string RevocationUnknownErrorCode = "CA_REVOCATION_UNKNOWN";
    public const string RevocationEvidenceExpiredErrorCode = "CA_REVOCATION_EVIDENCE_EXPIRED";
    public const string RevocationNotCheckedErrorCode = "CA_REVOCATION_NOT_CHECKED";
    public const string UntrustedRootErrorCode = "CA_UNTRUSTED_ROOT";
    public const string IssuerMismatchErrorCode = "CA_ISSUER_MISMATCH";

    public const string RevocationCheckVerified = "VERIFIED";
    public const string RevocationCheckRevoked = "REVOKED";
    public const string RevocationCheckRevokedAfterSigning = "REVOKED_AFTER_SIGNING";
    public const string RevocationCheckUnavailable = "UNAVAILABLE";
    public const string RevocationCheckInconclusive = "INCONCLUSIVE";
    public const string RevocationCheckDisabled = "DISABLED_BY_CONFIG";

    internal const X509ChainStatusFlags HardFailureFlags =
        X509ChainStatusFlags.NotSignatureValid |
        X509ChainStatusFlags.NotTimeValid |
        X509ChainStatusFlags.ExplicitDistrust |
        X509ChainStatusFlags.Cyclic |
        X509ChainStatusFlags.InvalidBasicConstraints |
        X509ChainStatusFlags.InvalidNameConstraints |
        X509ChainStatusFlags.HasNotPermittedNameConstraint |
        X509ChainStatusFlags.HasExcludedNameConstraint |
        X509ChainStatusFlags.InvalidPolicyConstraints;

    internal const X509ChainStatusFlags RevocationUnknownFlags =
        X509ChainStatusFlags.RevocationStatusUnknown |
        X509ChainStatusFlags.OfflineRevocation;

    private const X509ChainStatusFlags RevocationFlags = X509ChainStatusFlags.Revoked | RevocationUnknownFlags;

    private readonly ITrustedCaStore _trustStore;
    private readonly SignatureVerifierOptions _options;
    private readonly IHistoricalRevocationChecker _historicalRevocationChecker;
    private readonly ILogger<CertificateChainValidator> _logger;

    public CertificateChainValidator(
        ITrustedCaStore trustStore,
        IOptions<SignatureVerifierOptions> options,
        ILogger<CertificateChainValidator> logger)
        : this(trustStore, options, CreateDefaultHistoricalRevocationChecker(options), logger)
    {
    }

    public CertificateChainValidator(
        ITrustedCaStore trustStore,
        IOptions<SignatureVerifierOptions> options,
        IHistoricalRevocationChecker historicalRevocationChecker,
        ILogger<CertificateChainValidator> logger)
    {
        _trustStore = trustStore;
        _options = options.Value;
        _historicalRevocationChecker = historicalRevocationChecker;
        _logger = logger;

        if (_options.RevocationMode == X509RevocationMode.NoCheck)
        {
            _logger.LogWarning(
                "SECURITY: CA_REVOCATION_MODE=NoCheck. Certificate revocation (OCSP/CRL) is NOT verified; " +
                "every CA_CHAIN check will be reported as WARNING ({ErrorCode}). Use Online in production.",
                RevocationNotCheckedErrorCode);
        }
    }

    public AuditCheckResult Validate(
        X509Certificate2? signerCertificate,
        IReadOnlyCollection<X509Certificate2> embeddedCertificates,
        DateTimeOffset? signingTimeUtc)
    {
        if (signerCertificate is null)
        {
            return AuditCheckResult.Warning(
                AuditCheckCode.CA_CHAIN,
                "Signer certificate is not embedded in the signature; CA chain could not be verified.",
                AuditDetails.Of(("errorCode", OfflineErrorCode), ("reason", "SIGNER_CERTIFICATE_MISSING")));
        }

        var roots = _trustStore.GetRoots();
        if (roots.Count == 0)
        {
            return AuditCheckResult.Warning(
                AuditCheckCode.CA_CHAIN,
                $"No trusted Vietnamese Root CA certificates were found in '{_trustStore.SourcePath}'. " +
                "Signature integrity was verified independently, but the CA chain could not be verified.",
                AuditDetails.Of(
                    ("errorCode", OfflineErrorCode),
                    ("reason", "NO_TRUST_ANCHORS"),
                    ("issuer", signerCertificate.Issuer)));
        }

        CertificateChainAnalysis analysis;
        try
        {
            analysis = CertificateChainAnalyzer.Analyze(signerCertificate, embeddedCertificates, _trustStore, _options, signingTimeUtc);
        }
        catch (CryptographicException ex)
        {
            _logger.LogWarning(ex, "X509Chain build failed for certificate {Subject}.", signerCertificate.Subject);
            return AuditCheckResult.Warning(
                AuditCheckCode.CA_CHAIN,
                "CA chain could not be built (offline or unsupported certificate).",
                AuditDetails.Of(("errorCode", OfflineErrorCode), ("reason", "CHAIN_BUILD_ERROR"), ("error", ex.Message)));
        }

        using var _ = analysis;
        var built = analysis.Built;
        var chainPath = analysis.ChainPath;
        var verificationTime = analysis.VerificationTimeUtc;
        var historical = ResolveHistoricalRevocation(analysis, signingTimeUtc);
        var flags = historical?.EffectiveFlags ?? analysis.Flags;

        var revocationMode = _options.RevocationMode.ToString();

        if ((flags & X509ChainStatusFlags.Revoked) != 0)
        {
            _logger.LogWarning(
                "SECURITY: Signer certificate chain contains a REVOKED certificate. Subject={Subject}, Serial={Serial}.",
                signerCertificate.Subject,
                signerCertificate.SerialNumber);

            return AuditCheckResult.Fail(
                AuditCheckCode.CA_CHAIN,
                "Certificate chain is invalid: the signer (or an intermediate CA) certificate has been REVOKED by the issuing CA at or before the signing time.",
                Compact(AuditDetails.Of(
                    ("errorCode", RevokedErrorCode),
                    ("chainStatus", flags.ToString()),
                    ("chain", chainPath),
                    ("verificationTimeUtc", verificationTime),
                    ("revocationMode", revocationMode),
                    ("revocationCheck", RevocationCheckRevoked),
                    ("revocationSource", historical?.RevokedEvidence?.Source),
                    ("revocationDateUtc", FormatTime(historical?.RevokedEvidence?.RevocationTimeUtc)),
                    ("revocationReason", historical?.RevokedEvidence?.RevocationReason?.ToString()),
                    ("revocationEvidence", historical?.Summary),
                    ("crlSha256", historical?.CrlSha256))));
        }

        if (analysis.ForgedLink is { } forgedLink)
        {
            _logger.LogWarning(
                "SECURITY: Certificate '{Child}' names trusted CA '{Ca}' as issuer but its signature does not verify with that CA's key.",
                forgedLink.Child.Subject, forgedLink.TrustedParent.Subject);

            return IssuerMismatch(forgedLink.TrustedParent.SubjectName, forgedLink.TrustedParent, flags, chainPath, verificationTime, revocationMode);
        }

        if ((flags & HardFailureFlags) != 0)
        {
            return AuditCheckResult.Fail(
                AuditCheckCode.CA_CHAIN,
                $"Certificate chain is invalid: {flags}.",
                AuditDetails.Of(
                    ("errorCode", InvalidErrorCode),
                    ("chainStatus", flags.ToString()),
                    ("chain", chainPath),
                    ("verificationTimeUtc", verificationTime),
                    ("revocationMode", revocationMode)));
        }

        var endsAtTrustedRoot = analysis.EndsAtTrustedRoot;

        if ((built || historical is not null) && flags == X509ChainStatusFlags.NoError && endsAtTrustedRoot)
        {
            if (_options.RevocationMode == X509RevocationMode.NoCheck)
            {
                return AuditCheckResult.Warning(
                    AuditCheckCode.CA_CHAIN,
                    "Certificate chain is trusted by the Vietnamese CA trust store at signing time, but certificate revocation (OCSP/CRL) checking is disabled by configuration (CA_REVOCATION_MODE=NoCheck).",
                    AuditDetails.Of(
                        ("errorCode", RevocationNotCheckedErrorCode),
                        ("chain", chainPath),
                        ("verificationTimeUtc", verificationTime),
                        ("revocationMode", revocationMode),
                        ("revocationCheck", RevocationCheckDisabled)));
            }

            if (historical?.RevokedAfterSigning is { } revokedAfterSigning)
            {
                return AuditCheckResult.Warning(
                    AuditCheckCode.CA_CHAIN,
                    "Certificate chain was trusted at signing time, but the issuing CA has since REVOKED a certificate in the chain (revocation date is after the signing time). The signing time is asserted by the signer, so the invoice needs manual review.",
                    Compact(AuditDetails.Of(
                        ("errorCode", RevokedAfterSigningErrorCode),
                        ("chain", chainPath),
                        ("verificationTimeUtc", verificationTime),
                        ("revocationMode", revocationMode),
                        ("revocationCheck", RevocationCheckRevokedAfterSigning),
                        ("revocationSource", revokedAfterSigning.Source),
                        ("revocationDateUtc", FormatTime(revokedAfterSigning.RevocationTimeUtc)),
                        ("revocationReason", revokedAfterSigning.RevocationReason?.ToString()),
                        ("revocationEvidence", historical.Summary),
                        ("crlSha256", historical.CrlSha256))));
            }

            return AuditCheckResult.Pass(
                AuditCheckCode.CA_CHAIN,
                "Certificate chain is trusted by the Vietnamese CA trust store at signing time and the certificate is not revoked (OCSP/CRL verified).",
                Compact(AuditDetails.Of(
                    ("chain", chainPath),
                    ("verificationTimeUtc", verificationTime),
                    ("revocationMode", revocationMode),
                    ("revocationCheck", RevocationCheckVerified),
                    ("revocationEvidence", historical?.Summary),
                    ("crlSha256", historical?.CrlSha256))));
        }

        if (flags != X509ChainStatusFlags.NoError &&
            (flags & ~RevocationUnknownFlags) == X509ChainStatusFlags.NoError &&
            endsAtTrustedRoot)
        {
            var gap = historical?.Gap ?? RevocationGap.Unreachable;
            return AuditCheckResult.Warning(
                AuditCheckCode.CA_CHAIN,
                "Certificate chain is trusted by the Vietnamese CA trust store at signing time, but " + gap switch
                {
                    RevocationGap.EvidenceExpired => "a certificate in the chain has since expired and the issuing CA no longer publishes revocation data that proves its status at signing time.",
                    RevocationGap.Unusable => "the issuing CA does not provide revocation data (OCSP/CRL) that can be used to verify the certificate.",
                    _ => "the certificate revocation status could not be verified (OCSP/CRL server unreachable)."
                },
                Compact(AuditDetails.Of(
                    ("errorCode", gap == RevocationGap.EvidenceExpired ? RevocationEvidenceExpiredErrorCode : RevocationUnknownErrorCode),
                    ("chainStatus", flags.ToString()),
                    ("chain", chainPath),
                    ("verificationTimeUtc", verificationTime),
                    ("revocationMode", revocationMode),
                    ("revocationCheck", gap == RevocationGap.Unreachable ? RevocationCheckUnavailable : RevocationCheckInconclusive),
                    ("revocationEvidence", historical?.Summary),
                    ("crlSha256", historical?.CrlSha256))));
        }

        if (analysis.Top is { } top && !endsAtTrustedRoot)
        {
            var topIsSelfSigned = analysis.TopIsSelfSigned;
            if (analysis.ImpersonatedCa is { } impersonatedCa && analysis.ClaimedCaName is { } claimedCaName)
            {
                _logger.LogWarning(
                    "SECURITY: Certificate chain claims trusted CA '{CaName}' but is not signed by it. Signer={Subject}, Top={Top}.",
                    claimedCaName.Name, signerCertificate.Subject, top.Subject);

                return IssuerMismatch(claimedCaName, impersonatedCa, flags, chainPath, verificationTime, revocationMode);
            }

            if (topIsSelfSigned)
            {
                _logger.LogWarning(
                    "SECURITY: Certificate chain ends at a self-signed certificate that is not in the trusted VN CA store. Signer={Subject}, Root={Root}.",
                    signerCertificate.Subject, top.Subject);

                return AuditCheckResult.Fail(
                    AuditCheckCode.CA_CHAIN,
                    $"Certificate chain ends at the self-signed certificate '{top.Subject}', which is not a trusted Vietnamese Root CA.",
                    AuditDetails.Of(
                        ("errorCode", UntrustedRootErrorCode),
                        ("untrustedRoot", top.Subject),
                        ("chainStatus", flags.ToString()),
                        ("chain", chainPath),
                        ("verificationTimeUtc", verificationTime),
                        ("revocationMode", revocationMode)));
            }

            var similarTrustedCa = FindTrustedCaWithSameCommonName(top, roots.Concat(_trustStore.GetIntermediates()));
            _logger.LogWarning(
                "SECURITY: Certificate issuer '{Issuer}' is not in the trusted VN CA store. Signer={Subject}, SimilarTrustedCa={SimilarTrustedCa}.",
                top.Issuer, signerCertificate.Subject, similarTrustedCa?.Subject);

            return AuditCheckResult.Warning(
                AuditCheckCode.CA_CHAIN,
                $"The certificate was issued by '{top.Issuer}', which is not in the trusted Vietnamese CA store, so the signer's identity could not be verified.",
                Compact(AuditDetails.Of(
                    ("errorCode", UnknownIssuerErrorCode),
                    ("unknownIssuer", top.Issuer),
                    ("similarTrustedCa", similarTrustedCa?.Subject),
                    ("chainStatus", flags.ToString()),
                    ("chain", chainPath),
                    ("verificationTimeUtc", verificationTime),
                    ("revocationMode", revocationMode))));
        }

        return AuditCheckResult.Warning(
            AuditCheckCode.CA_CHAIN,
            $"CA chain could not be fully verified (missing Root/Intermediate CA or OCSP/CRL offline): {flags}.",
            AuditDetails.Of(
                ("errorCode", OfflineErrorCode),
                ("chainStatus", flags.ToString()),
                ("chain", chainPath),
                ("verificationTimeUtc", verificationTime),
                ("revocationMode", revocationMode)));
    }

    private static X509Certificate2? FindTrustedCaWithSameCommonName(
        X509Certificate2 certificate,
        IEnumerable<X509Certificate2> trustedCas)
    {
        var issuerName = NormalizeCommonName(certificate.GetNameInfo(X509NameType.SimpleName, true));
        return issuerName.Length == 0
            ? null
            : trustedCas.FirstOrDefault(ca =>
                NormalizeCommonName(ca.GetNameInfo(X509NameType.SimpleName, false)) == issuerName);
    }

    private static string NormalizeCommonName(string name) =>
        string.Concat(name.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private static AuditCheckResult IssuerMismatch(
        X500DistinguishedName claimedIssuer,
        X509Certificate2 trustedCa,
        X509ChainStatusFlags flags,
        string chainPath,
        string verificationTime,
        string revocationMode) =>
        AuditCheckResult.Fail(
            AuditCheckCode.CA_CHAIN,
            $"Certificate chain claims to be issued by the trusted CA '{claimedIssuer.Name}', but it is not signed by that CA's key: the issuer name is forged.",
            AuditDetails.Of(
                ("errorCode", IssuerMismatchErrorCode),
                ("claimedIssuer", claimedIssuer.Name),
                ("trustedCaThumbprint", trustedCa.Thumbprint),
                ("chainStatus", flags.ToString()),
                ("chain", chainPath),
                ("verificationTimeUtc", verificationTime),
                ("revocationMode", revocationMode)));

    public static string NormalizeDistinguishedName(X500DistinguishedName name) =>
        CertificateChainAnalyzer.NormalizeDistinguishedName(name);

    private HistoricalRevocationOutcome? ResolveHistoricalRevocation(
        CertificateChainAnalysis analysis,
        DateTimeOffset? signingTimeUtc)
    {
        if (_options.RevocationMode != X509RevocationMode.Online ||
            signingTimeUtc is not { } signingTime ||
            !analysis.EndsAtTrustedRoot ||
            analysis.ForgedLink is not null ||
            (analysis.Flags & HardFailureFlags) != X509ChainStatusFlags.NoError ||
            (analysis.Flags & RevocationFlags) == X509ChainStatusFlags.NoError)
        {
            return null;
        }

        var elements = analysis.Elements;
        if (!elements.Any(e => (e.Flags & RevocationFlags) != X509ChainStatusFlags.NoError))
        {
            return null;
        }

        var effective = analysis.Flags & ~RevocationFlags;
        RevocationEvidence? revokedEvidence = null;
        RevocationEvidence? revokedAfterSigning = null;
        var summary = new List<string>();
        var crls = new List<string>();
        var unknownReasons = new List<string>();

        for (var i = 0; i < elements.Count; i++)
        {
            var (certificate, elementFlags) = elements[i];
            var elementRevocation = elementFlags & RevocationFlags;
            if (elementRevocation == X509ChainStatusFlags.NoError)
            {
                continue;
            }

            if (i == elements.Count - 1)
            {
                effective |= elementRevocation;
                continue;
            }

            var evidence = _historicalRevocationChecker.Check(certificate, elements[i + 1].Certificate, signingTime);
            summary.Add(Describe(certificate, evidence));
            crls.AddRange(evidence.CrlSha256);
            var revokedAfter = evidence is { Status: RevocationStatus.Revoked, RevocationTimeUtc: { } revokedAt } && revokedAt > signingTime;

            if ((elementFlags & X509ChainStatusFlags.Revoked) != 0)
            {
                if (revokedAfter)
                {
                    revokedAfterSigning ??= evidence;
                }
                else
                {
                    effective |= X509ChainStatusFlags.Revoked;
                    revokedEvidence ??= evidence.Status == RevocationStatus.Revoked ? evidence : null;
                }

                continue;
            }

            switch (evidence.Status)
            {
                case RevocationStatus.Good:
                    break;
                case RevocationStatus.Revoked when revokedAfter:
                    revokedAfterSigning ??= evidence;
                    break;
                case RevocationStatus.Revoked:
                    effective |= X509ChainStatusFlags.Revoked;
                    revokedEvidence ??= evidence;
                    break;
                default:
                    effective |= elementRevocation & RevocationUnknownFlags;
                    unknownReasons.AddRange(evidence.Reason.Split(';'));
                    break;
            }
        }

        _logger.LogInformation(
            "Historical revocation check at signing time {SigningTime:O}: {Summary}",
            signingTime,
            string.Join(" | ", summary));

        return new HistoricalRevocationOutcome(
            effective,
            revokedEvidence,
            revokedAfterSigning,
            ClassifyGap(unknownReasons),
            summary.Count == 0 ? null : string.Join(" | ", summary),
            crls.Count == 0 ? null : string.Join(';', crls.Distinct(StringComparer.Ordinal)));
    }

    private static RevocationGap ClassifyGap(IReadOnlyCollection<string> reasons)
    {
        if (reasons.Count == 0 ||
            reasons.Any(r => r is HistoricalRevocationChecker.CrlUnavailableReason or HistoricalRevocationChecker.OcspUnavailableReason))
        {
            return RevocationGap.Unreachable;
        }

        return reasons.All(r => r is HistoricalRevocationChecker.CrlExpiredCertificateRemovedReason
            or HistoricalRevocationChecker.OcspExpiredCertificateReason)
            ? RevocationGap.EvidenceExpired
            : RevocationGap.Unusable;
    }

    private static string Describe(X509Certificate2 certificate, RevocationEvidence evidence)
    {
        var name = certificate.GetNameInfo(X509NameType.SimpleName, false);
        var source = evidence.Source is null ? string.Empty : $" via {evidence.Source}";
        return evidence.Status switch
        {
            RevocationStatus.Good => $"{name}: GOOD{source} (evidence {FormatTime(evidence.EvidenceTimeUtc)})",
            RevocationStatus.Revoked => $"{name}: REVOKED{source} at {FormatTime(evidence.RevocationTimeUtc)}",
            _ => $"{name}: UNKNOWN ({evidence.Reason})"
        };
    }

    private static string? FormatTime(DateTimeOffset? value) =>
        value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static IHistoricalRevocationChecker CreateDefaultHistoricalRevocationChecker(IOptions<SignatureVerifierOptions> options) =>
        new HistoricalRevocationChecker(
            new HttpRevocationDataSource(NullLogger<HttpRevocationDataSource>.Instance),
            new FileSystemCrlArchive(options, NullLogger<FileSystemCrlArchive>.Instance),
            options,
            TimeProvider.System,
            NullLogger<HistoricalRevocationChecker>.Instance);

    private static IReadOnlyDictionary<string, string?> Compact(IReadOnlyDictionary<string, string?> details) =>
        details.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    private sealed record HistoricalRevocationOutcome(
        X509ChainStatusFlags EffectiveFlags,
        RevocationEvidence? RevokedEvidence,
        RevocationEvidence? RevokedAfterSigning,
        RevocationGap Gap,
        string? Summary,
        string? CrlSha256);

    private enum RevocationGap
    {
        Unreachable,
        Unusable,
        EvidenceExpired
    }
}
