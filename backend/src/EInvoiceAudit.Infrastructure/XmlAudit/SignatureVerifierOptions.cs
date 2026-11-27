using System.Security.Cryptography.X509Certificates;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public sealed class SignatureVerifierOptions
{
    /// <summary>Directory containing Vietnamese Root / Intermediate CA certificates (.cer/.crt/.pem/.der).</summary>
    public string VnCaCertsPath { get; set; } = "/app/certs/vn-ca";

    /// <summary>OCSP/CRL revocation mode. Offline/timeout results degrade to WARNING (CA_UNVERIFIED_OFFLINE).</summary>
    public X509RevocationMode RevocationMode { get; set; } = X509RevocationMode.Online;

    public int RevocationTimeoutSeconds { get; set; } = 5;

    public bool DisableCertificateDownloads { get; set; }

    /// <summary>Signing more than N days after <c>NLap</c> is flagged as WARNING (abnormal delay).</summary>
    public int MaxSigningDelayDays { get; set; } = 1;
}
