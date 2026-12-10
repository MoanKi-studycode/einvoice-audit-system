using System.Security.Cryptography.X509Certificates;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public sealed class SignatureVerifierOptions
{
    public string VnCaCertsPath { get; set; } = "/app/certs/vn-ca";

    public X509RevocationMode RevocationMode { get; set; } = X509RevocationMode.Online;

    public int RevocationTimeoutSeconds { get; set; } = 5;

    public bool DisableCertificateDownloads { get; set; }

    public int MaxSigningDelayDays { get; set; } = 1;
}
