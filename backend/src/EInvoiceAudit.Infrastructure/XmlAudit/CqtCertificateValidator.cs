using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public sealed record CqtCertificateTrustResult(
    AuditCheckStatus Status,
    string Code,
    string Message,
    IReadOnlyDictionary<string, string?> Details);

public interface ICqtCertificateValidator
{
    CqtCertificateTrustResult Validate(
        X509Certificate2 cqtCertificate,
        IReadOnlyCollection<X509Certificate2> embeddedCertificates,
        DateTimeOffset? verificationTimeUtc);
}

public sealed class CqtCertificateValidator : ICqtCertificateValidator
{
    public const string TrustedCode = "CQT_CERT_TRUSTED";
    public const string SelfSignedErrorCode = "CQT_CERT_SELF_SIGNED";
    public const string UntrustedErrorCode = "CQT_CERT_UNTRUSTED";
    public const string IssuerMismatchErrorCode = "CQT_ISSUER_MISMATCH";
    public const string RevokedErrorCode = "CQT_CERT_REVOKED";
    public const string IdentityMismatchErrorCode = "CQT_IDENTITY_MISMATCH";
    public const string TrustAnchorMissingErrorCode = "CQT_TRUST_ANCHOR_MISSING";

    public const string NoTrustAnchorsReason = "NO_CQT_TRUST_ANCHORS";
    public const string IssuerNotInStoreReason = "ISSUER_NOT_IN_CQT_STORE";
    public const string ChainBuildErrorReason = "CHAIN_BUILD_ERROR";

    private readonly ITrustedCaStore _trustStore;
    private readonly SignatureVerifierOptions _options;
    private readonly IReadOnlyList<string> _signerNames;
    private readonly ILogger<CqtCertificateValidator> _logger;

    public CqtCertificateValidator(
        ITrustedCaStore cqtTrustStore,
        IOptions<SignatureVerifierOptions> options,
        ILogger<CqtCertificateValidator> logger)
    {
        _trustStore = cqtTrustStore;
        _options = options.Value;
        _logger = logger;
        _signerNames = (_options.CqtSignerNames.Count == 0 ? SignatureVerifierOptions.DefaultCqtSignerNames : _options.CqtSignerNames)
            .Select(VietnameseTextNormalizer.NormalizeName)
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public CqtCertificateTrustResult Validate(
        X509Certificate2 cqtCertificate,
        IReadOnlyCollection<X509Certificate2> embeddedCertificates,
        DateTimeOffset? verificationTimeUtc)
    {
        ArgumentNullException.ThrowIfNull(cqtCertificate);

        var details = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["cqtCertificateSubject"] = cqtCertificate.Subject,
            ["cqtCertificateIssuer"] = cqtCertificate.Issuer,
            ["cqtCertificateThumbprint"] = cqtCertificate.Thumbprint,
            ["cqtTrustStore"] = _trustStore.SourcePath
        };

        if (FileSystemTrustedCaStore.IsSelfSigned(cqtCertificate))
        {
            LogRejected(cqtCertificate, SelfSignedErrorCode);
            return Fail(SelfSignedErrorCode,
                $"Tax authority (CQT) signature uses the self-signed certificate '{cqtCertificate.Subject}', which is never issued to the tax authority.",
                details);
        }

        CertificateChainAnalysis analysis;
        try
        {
            analysis = CertificateChainAnalyzer.Analyze(cqtCertificate, embeddedCertificates, _trustStore, _options, verificationTimeUtc);
        }
        catch (CryptographicException ex)
        {
            _logger.LogWarning(ex, "X509Chain build failed for CQT certificate {Subject}.", cqtCertificate.Subject);
            details["reason"] = ChainBuildErrorReason;
            details["error"] = ex.Message;
            return Warning(TrustAnchorMissingErrorCode,
                "Tax authority (CQT) certificate chain could not be built; the CQT signature is not trusted.",
                details);
        }

        using var ownedAnalysis = analysis;
        var flags = analysis.Flags;
        details["cqtChain"] = analysis.ChainPath;
        details["cqtChainStatus"] = flags.ToString();
        details["cqtVerificationTimeUtc"] = analysis.VerificationTimeUtc;

        if ((flags & X509ChainStatusFlags.Revoked) != 0)
        {
            LogRejected(cqtCertificate, RevokedErrorCode);
            return Fail(RevokedErrorCode,
                "Tax authority (CQT) certificate (or its issuing CA) has been REVOKED.",
                details);
        }

        if (analysis.ForgedLink is { } forgedLink)
        {
            details["claimedIssuer"] = forgedLink.TrustedParent.Subject;
            LogRejected(cqtCertificate, IssuerMismatchErrorCode);
            return Fail(IssuerMismatchErrorCode,
                $"Tax authority (CQT) certificate claims to be issued by the trusted CA '{forgedLink.TrustedParent.Subject}', but it is not signed by that CA's key.",
                details);
        }

        if (analysis.ImpersonatedCa is { } impersonatedCa && analysis.ClaimedCaName is { } claimedCaName)
        {
            details["claimedIssuer"] = claimedCaName.Name;
            details["trustedCaThumbprint"] = impersonatedCa.Thumbprint;
            LogRejected(cqtCertificate, IssuerMismatchErrorCode);
            return Fail(IssuerMismatchErrorCode,
                $"Tax authority (CQT) certificate chain claims the trusted CA '{claimedCaName.Name}', but it is not signed by that CA's key: the issuer name is forged.",
                details);
        }

        if ((flags & CertificateChainValidator.HardFailureFlags) != 0)
        {
            LogRejected(cqtCertificate, UntrustedErrorCode);
            return Fail(UntrustedErrorCode,
                $"Tax authority (CQT) certificate chain is invalid: {flags}.",
                details);
        }

        if (analysis.EndsAtTrustedRoot)
        {
            if ((flags & ~CertificateChainValidator.RevocationUnknownFlags) != X509ChainStatusFlags.NoError)
            {
                LogRejected(cqtCertificate, UntrustedErrorCode);
                return Fail(UntrustedErrorCode,
                    $"Tax authority (CQT) certificate chain is invalid: {flags}.",
                    details);
            }

            details["cqtRevocationCheck"] = RevocationCheck(flags);

            if (!HasTaxAuthorityIdentity(cqtCertificate))
            {
                details["expectedSignerNames"] = string.Join("; ", _signerNames);
                LogRejected(cqtCertificate, IdentityMismatchErrorCode);
                return Fail(IdentityMismatchErrorCode,
                    $"Tax authority (CQT) certificate '{cqtCertificate.Subject}' chains to a trusted CQT root but is not issued to the tax authority.",
                    details);
            }

            return new CqtCertificateTrustResult(
                AuditCheckStatus.PASS,
                TrustedCode,
                "Tax authority (CQT) certificate chains to a trusted root in the CQT trust store.",
                details);
        }

        if (analysis.TopIsSelfSigned && analysis.Top is { } untrustedRoot)
        {
            details["untrustedRoot"] = untrustedRoot.Subject;
            LogRejected(cqtCertificate, UntrustedErrorCode);
            return Fail(UntrustedErrorCode,
                $"Tax authority (CQT) certificate chain ends at the self-signed certificate '{untrustedRoot.Subject}', which is not in the CQT trust store '{_trustStore.SourcePath}' (CQT_CA_CERTS_PATH).",
                details);
        }

        if (_trustStore.GetRoots().Count == 0)
        {
            details["reason"] = NoTrustAnchorsReason;
            return Warning(TrustAnchorMissingErrorCode,
                $"No tax authority (CQT) Root CA is configured in '{_trustStore.SourcePath}' (CQT_CA_CERTS_PATH); the CQT signature is cryptographically intact but its certificate chain is not trusted.",
                details);
        }

        details["reason"] = IssuerNotInStoreReason;
        return Warning(TrustAnchorMissingErrorCode,
            $"Tax authority (CQT) certificate issuer '{cqtCertificate.Issuer}' does not chain to a Root CA in the CQT trust store '{_trustStore.SourcePath}'.",
            details);
    }

    private bool HasTaxAuthorityIdentity(X509Certificate2 certificate)
    {
        var candidates = new[]
        {
            certificate.GetNameInfo(X509NameType.SimpleName, false),
            ReadRelativeDistinguishedName(certificate.SubjectName, "O")
        };

        return candidates
            .Select(VietnameseTextNormalizer.NormalizeName)
            .Where(value => value.Length > 0)
            .Any(value => _signerNames.Any(name => ContainsWords(value, name)));
    }

    private static string? ReadRelativeDistinguishedName(X500DistinguishedName name, string attribute)
    {
        var prefix = attribute + "=";
        return name.Decode(X500DistinguishedNameFlags.UseNewLines | X500DistinguishedNameFlags.DoNotUseQuotes)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(component => component.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];
    }

    private static bool ContainsWords(string value, string words) =>
        $" {value} ".Contains($" {words} ", StringComparison.Ordinal);

    private string RevocationCheck(X509ChainStatusFlags flags)
    {
        if (_options.RevocationMode == X509RevocationMode.NoCheck)
        {
            return CertificateChainValidator.RevocationCheckDisabled;
        }

        return (flags & CertificateChainValidator.RevocationUnknownFlags) != 0
            ? CertificateChainValidator.RevocationCheckUnavailable
            : CertificateChainValidator.RevocationCheckVerified;
    }

    private void LogRejected(X509Certificate2 certificate, string code) =>
        _logger.LogWarning(
            "SECURITY: Tax authority (CQT) signature certificate rejected ({Code}). Subject={Subject}, Issuer={Issuer}, Thumbprint={Thumbprint}.",
            code, certificate.Subject, certificate.Issuer, certificate.Thumbprint);

    private static CqtCertificateTrustResult Fail(string code, string message, Dictionary<string, string?> details) =>
        new(AuditCheckStatus.FAIL, code, message, details);

    private static CqtCertificateTrustResult Warning(string code, string message, Dictionary<string, string?> details) =>
        new(AuditCheckStatus.WARNING, code, message, details);
}
