using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace EInvoiceAudit.TestFixtures;

public static class TestPki
{
    public static readonly DateTimeOffset ValidFrom = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset ValidTo = new(2028, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly Lazy<X509Certificate2> SharedRootLazy = new(
        () => CreateRoot("CN=EInvoiceAudit Test Root CA, O=EInvoiceAudit Tests, C=VN"),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static X509Certificate2 SharedRoot => SharedRootLazy.Value;

    public static byte[] SharedRootCertificateBytes => SharedRoot.Export(X509ContentType.Cert);

    private static readonly Lazy<X509Certificate2> SharedCqtRootLazy = new(
        () => CreateRoot("CN=EInvoiceAudit Test CQT Root CA, O=EInvoiceAudit Tests, C=VN"),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static X509Certificate2 SharedCqtRoot => SharedCqtRootLazy.Value;

    public static byte[] SharedCqtRootCertificateBytes => SharedCqtRoot.Export(X509ContentType.Cert);

    public static X509Certificate2 CreateRoot(string subject)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var created = request.CreateSelfSigned(ValidFrom, ValidTo);
        return Persist(created);
    }

    public static X509Certificate2 IssueIntermediate(X509Certificate2 issuer, string subject, string? crlUrl = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(issuer, true, false));
        if (crlUrl is not null)
        {
            request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(new[] { crlUrl }));
        }

        using var publicOnly = request.Create(issuer, ValidFrom, ValidTo, NewSerial());
        using var withKey = publicOnly.CopyWithPrivateKey(key);
        return Persist(withKey);
    }

    public static X509Certificate2 IssueLeaf(X509Certificate2 issuer, string subject, DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(issuer, true, false));
        using var publicOnly = request.Create(issuer, notBefore, notAfter, NewSerial());
        using var withKey = publicOnly.CopyWithPrivateKey(key);
        return Persist(withKey);
    }

    public static X509Certificate2 PublicOnly(X509Certificate2 certificate) =>
        new(certificate.Export(X509ContentType.Cert));

    private static byte[] NewSerial()
    {
        var serial = new byte[12];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7F;
        return serial;
    }

    private static X509Certificate2 Persist(X509Certificate2 certificate) =>
        new(certificate.Export(X509ContentType.Pkcs12), (string?)null, X509KeyStorageFlags.Exportable);
}
