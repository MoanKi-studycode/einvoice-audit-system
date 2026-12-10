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
/// at <c>VerificationTime = SigningTime</c>. Revocation status is reported explicitly and never
/// silently upgraded to PASS:
/// <list type="bullet">
/// <item>Certificate revoked by its CA → FAIL (<c>CA_CERT_REVOKED</c>).</item>
/// <item>Other cryptographic chain defects (bad signature, expired at signing time, distrust) → FAIL (<c>CA_CHAIN_INVALID</c>).</item>
/// <item>Chain trusted but OCSP/CRL unreachable → WARNING (<c>CA_REVOCATION_UNKNOWN</c>).</item>
/// <item>Chain trusted but revocation checking disabled by configuration (<c>NoCheck</c>) → WARNING (<c>CA_REVOCATION_NOT_CHECKED</c>).</item>
/// <item>Missing anchors / chain cannot be built → WARNING (<c>CA_UNVERIFIED_OFFLINE</c>).</item>
/// </list>
/// PASS is returned only when the chain is trusted AND revocation was verified online/offline-cache with no error.
/// </summary>
public sealed class CertificateChainValidator : ICertificateChainValidator
{
    public const string OfflineErrorCode = "CA_UNVERIFIED_OFFLINE";
    public const string InvalidErrorCode = "CA_CHAIN_INVALID";
    public const string RevokedErrorCode = "CA_CERT_REVOKED";
    public const string RevocationUnknownErrorCode = "CA_REVOCATION_UNKNOWN";
    public const string RevocationNotCheckedErrorCode = "CA_REVOCATION_NOT_CHECKED";

    public const string RevocationCheckVerified = "VERIFIED";
    public const string RevocationCheckRevoked = "REVOKED";
    public const string RevocationCheckUnavailable = "UNAVAILABLE";
    public const string RevocationCheckDisabled = "DISABLED_BY_CONFIG";

    private const X509ChainStatusFlags HardFailureFlags =
        X509ChainStatusFlags.NotSignatureValid |
        X509ChainStatusFlags.NotTimeValid |
        X509ChainStatusFlags.ExplicitDistrust |
        X509ChainStatusFlags.Cyclic |
        X509ChainStatusFlags.InvalidBasicConstraints |
        X509ChainStatusFlags.InvalidNameConstraints |
        X509ChainStatusFlags.HasNotPermittedNameConstraint |
        X509ChainStatusFlags.HasExcludedNameConstraint |
        X509ChainStatusFlags.InvalidPolicyConstraints;

    private const X509ChainStatusFlags RevocationUnknownFlags =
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

        var revocationMode = _options.RevocationMode.ToString();

        // 1. Revoked by the issuing CA → FAIL regardless of any other status.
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

        // 2. Other cryptographic / policy chain defects → FAIL.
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

        var endsAtTrustedRoot = EndsAtTrustedRoot(chain, roots);

        // 3. Chain fully trusted with no status flags.
        if (built && flags == X509ChainStatusFlags.NoError && endsAtTrustedRoot)
        {
            if (_options.RevocationMode == X509RevocationMode.NoCheck)
            {
                // Revocation checking deliberately disabled: the chain is structurally trusted but we cannot
                // claim the certificate is not revoked, so this is never a PASS.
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

        // 4. Chain trusted, but the ONLY problem is that OCSP/CRL could not be reached → WARNING (needs review).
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

        // 5. Untrusted root, partial chain, missing intermediates, etc.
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

    private static bool EndsAtTrustedRoot(X509Chain chain, IReadOnlyList<X509Certificate2> trustedRoots)
    {
        if (chain.ChainElements.Count == 0 || trustedRoots.Count == 0)
        {
            return false;
        }

        var topThumbprint = chain.ChainElements[^1].Certificate.Thumbprint;
        return trustedRoots.Any(r => string.Equals(r.Thumbprint, topThumbprint, StringComparison.OrdinalIgnoreCase));
    }
}
