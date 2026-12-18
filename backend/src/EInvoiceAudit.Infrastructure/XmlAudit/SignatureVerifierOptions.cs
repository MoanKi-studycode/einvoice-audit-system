using System.Security.Cryptography.X509Certificates;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public sealed class SignatureVerifierOptions
{
    public static readonly IReadOnlyList<string> DefaultCqtSignerNames = new[] { "Tổng cục Thuế", "Cục Thuế" };

    public string VnCaCertsPath { get; set; } = "/app/certs/vn-ca";

    public string CqtCaCertsPath { get; set; } = "/app/certs/cqt-ca";

    public string PinnedCrlsPath { get; set; } = "/app/certs/crl";

    public string CrlArchivePath { get; set; } = "/app/data/crl-archive";

    public IReadOnlyList<string> CqtSignerNames { get; set; } = DefaultCqtSignerNames;

    public X509RevocationMode RevocationMode { get; set; } = X509RevocationMode.Online;

    public int RevocationTimeoutSeconds { get; set; } = 5;

    public bool DisableCertificateDownloads { get; set; }

    public int MaxSigningDelayDays { get; set; } = 1;
}
