using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;
using Microsoft.Extensions.Logging;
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
    public const string InvalidErrorCode = "CA_CHAIN_INVALID";
    public const string RevokedErrorCode = "CA_CERT_REVOKED";
    public const string RevocationUnknownErrorCode = "CA_REVOCATION_UNKNOWN";
    public const string RevocationNotCheckedErrorCode = "CA_REVOCATION_NOT_CHECKED";
    public const string UntrustedRootErrorCode = "CA_UNTRUSTED_ROOT";
    public const string IssuerMismatchErrorCode = "CA_ISSUER_MISMATCH";

    public const string RevocationCheckVerified = "VERIFIED";
    public const string RevocationCheckRevoked = "REVOKED";
    public const string RevocationCheckUnavailable = "UNAVAILABLE";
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

    private readonly ITrustedCaStore _trustStore;
    private readonly SignatureVerifierOptions _options;
    private readonly ILogger<CertificateChainValidator> _logger;

    public CertificateChainValidator(
        ITrustedCaStore trustStore,
        IOptions<SignatureVerifierOptions> options,
        ILogger<CertificateChainValidator> logger)
    {
        _trustStore = trustStore;
        _options = options.Value;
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
        var flags = analysis.Flags;
        var chainPath = analysis.ChainPath;
        var verificationTime = analysis.VerificationTimeUtc;

        var revocationMode = _options.RevocationMode.ToString();

        if ((flags & X509ChainStatusFlags.Revoked) != 0)
        {
            _logger.LogWarning(
                "SECURITY: Signer certificate chain contains a REVOKED certificate. Subject={Subject}, Serial={Serial}.",
                signerCertificate.Subject,
                signerCertificate.SerialNumber);

            return AuditCheckResult.Fail(
                AuditCheckCode.CA_CHAIN,
                "Certificate chain is invalid: the signer (or an intermediate CA) certificate has been REVOKED by the issuing CA.",
                AuditDetails.Of(
                    ("errorCode", RevokedErrorCode),
                    ("chainStatus", flags.ToString()),
                    ("chain", chainPath),
                    ("verificationTimeUtc", verificationTime),
                    ("revocationMode", revocationMode),
                    ("revocationCheck", RevocationCheckRevoked)));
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

        if (built && flags == X509ChainStatusFlags.NoError && endsAtTrustedRoot)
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

            return AuditCheckResult.Pass(
                AuditCheckCode.CA_CHAIN,
                "Certificate chain is trusted by the Vietnamese CA trust store at signing time and the certificate is not revoked (OCSP/CRL verified).",
                AuditDetails.Of(
                    ("chain", chainPath),
                    ("verificationTimeUtc", verificationTime),
                    ("revocationMode", revocationMode),
                    ("revocationCheck", RevocationCheckVerified)));
        }

        if (flags != X509ChainStatusFlags.NoError &&
            (flags & ~RevocationUnknownFlags) == X509ChainStatusFlags.NoError &&
            endsAtTrustedRoot)
        {
            return AuditCheckResult.Warning(
                AuditCheckCode.CA_CHAIN,
                "Certificate chain is trusted by the Vietnamese CA trust store at signing time, but the certificate revocation status could not be verified (OCSP/CRL server unreachable).",
                AuditDetails.Of(
                    ("errorCode", RevocationUnknownErrorCode),
                    ("chainStatus", flags.ToString()),
                    ("chain", chainPath),
                    ("verificationTimeUtc", verificationTime),
                    ("revocationMode", revocationMode),
                    ("revocationCheck", RevocationCheckUnavailable)));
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
}
