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

/// <summary>
/// <c>X509Chain</c> validation against the local VN CA trust store (<c>CustomRootTrust</c>)
/// at <c>VerificationTime = SigningTime</c>. Missing anchors / OCSP-CRL offline → WARNING
/// (<c>CA_UNVERIFIED_OFFLINE</c>), never FAIL. Cryptographic chain defects (revoked, bad signature,
/// expired at signing time) → FAIL.
/// </summary>
public sealed class CertificateChainValidator : ICertificateChainValidator
{
    public const string OfflineErrorCode = "CA_UNVERIFIED_OFFLINE";
    public const string InvalidErrorCode = "CA_CHAIN_INVALID";

    private const X509ChainStatusFlags HardFailureFlags =
        X509ChainStatusFlags.Revoked |
        X509ChainStatusFlags.NotSignatureValid |
        X509ChainStatusFlags.NotTimeValid |
        X509ChainStatusFlags.ExplicitDistrust |
        X509ChainStatusFlags.Cyclic |
        X509ChainStatusFlags.InvalidBasicConstraints |
        X509ChainStatusFlags.InvalidNameConstraints |
        X509ChainStatusFlags.HasNotPermittedNameConstraint |
        X509ChainStatusFlags.HasExcludedNameConstraint |
        X509ChainStatusFlags.InvalidPolicyConstraints;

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

        using var chain = new X509Chain();
        var policy = chain.ChainPolicy;
        policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        policy.CustomTrustStore.AddRange(roots.ToArray());
        policy.ExtraStore.AddRange(_trustStore.GetIntermediates().ToArray());
        foreach (var embedded in embeddedCertificates)
        {
            if (!string.Equals(embedded.Thumbprint, signerCertificate.Thumbprint, StringComparison.OrdinalIgnoreCase))
            {
                policy.ExtraStore.Add(embedded);
            }
        }

        policy.RevocationMode = _options.RevocationMode;
        policy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        policy.UrlRetrievalTimeout = TimeSpan.FromSeconds(Math.Max(1, _options.RevocationTimeoutSeconds));
        policy.DisableCertificateDownloads = _options.DisableCertificateDownloads;
        if (signingTimeUtc is { } signingTime)
        {
            policy.VerificationTime = signingTime.UtcDateTime;
            policy.VerificationTimeIgnored = false;
        }

        bool built;
        try
        {
            built = chain.Build(signerCertificate);
        }
        catch (CryptographicException ex)
        {
            _logger.LogWarning(ex, "X509Chain build failed for certificate {Subject}.", signerCertificate.Subject);
            return AuditCheckResult.Warning(
                AuditCheckCode.CA_CHAIN,
                "CA chain could not be built (offline or unsupported certificate).",
                AuditDetails.Of(("errorCode", OfflineErrorCode), ("reason", "CHAIN_BUILD_ERROR"), ("error", ex.Message)));
        }

        var flags = X509ChainStatusFlags.NoError;
        foreach (var status in chain.ChainStatus)
        {
            flags |= status.Status;
        }

        foreach (var element in chain.ChainElements)
        {
            foreach (var status in element.ChainElementStatus)
            {
                flags |= status.Status;
            }
        }

        var chainPath = string.Join(" -> ", chain.ChainElements.Select(e => e.Certificate.GetNameInfo(X509NameType.SimpleName, false)));
        var verificationTime = (signingTimeUtc ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture);

        if (built && flags == X509ChainStatusFlags.NoError)
        {
            return AuditCheckResult.Pass(
                AuditCheckCode.CA_CHAIN,
                "Certificate chain is trusted by the Vietnamese CA trust store at signing time.",
                AuditDetails.Of(("chain", chainPath), ("verificationTimeUtc", verificationTime)));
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
                    ("verificationTimeUtc", verificationTime)));
        }

        return AuditCheckResult.Warning(
            AuditCheckCode.CA_CHAIN,
            $"CA chain could not be fully verified (missing Root/Intermediate CA or OCSP/CRL offline): {flags}.",
            AuditDetails.Of(
                ("errorCode", OfflineErrorCode),
                ("chainStatus", flags.ToString()),
                ("chain", chainPath),
                ("verificationTimeUtc", verificationTime)));
    }
}
