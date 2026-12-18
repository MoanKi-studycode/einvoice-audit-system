using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public sealed class FileSystemTrustedCaStoreTests : IDisposable
{
    private static readonly DateTimeOffset SigningTime = new(2026, 6, 1, 3, 0, 0, TimeSpan.Zero);

    private readonly string _storeDirectory = Path.Combine(Path.GetTempPath(), "einvoice-ca-store-test-" + Guid.NewGuid().ToString("N"));
    private readonly X509Certificate2 _root = TestPki.CreateRoot("CN=Test National Root CA, O=Test Root, C=VN");
    private readonly X509Certificate2 _derBundleIntermediate;
    private readonly X509Certificate2 _pemBundleIntermediate;
    private readonly X509Certificate2 _pemFileIntermediate;

    public FileSystemTrustedCaStoreTests()
    {
        _derBundleIntermediate = TestPki.IssueIntermediate(_root, "CN=Vendor DER Bundle CA, O=Vendor A, C=VN");
        _pemBundleIntermediate = TestPki.IssueIntermediate(_root, "CN=Vendor PEM Bundle CA, O=Vendor B, C=VN");
        _pemFileIntermediate = TestPki.IssueIntermediate(_root, "CN=Vendor PEM File CA, O=Vendor C, C=VN");
        Directory.CreateDirectory(_storeDirectory);
    }

    [Fact]
    public void Store_Should_Load_Subdirectories_Der_And_Pem_Pkcs7_And_Multi_Pem_Without_Duplicates()
    {
        using var timestampingLeaf = TestPki.IssueLeaf(_root, "CN=Vendor Timestamping, O=Vendor A, C=VN", TestPki.ValidFrom, TestPki.ValidTo);
        WriteFile("vn-root-ca.cer", _root.Export(X509ContentType.Cert));
        WriteFile(Path.Combine("certificate-ca", "VendorA.p7b"), DerPkcs7(_derBundleIntermediate, _root));
        WriteFile(Path.Combine("certificate-ca", "nested", "VendorB.p7b"), Encoding.ASCII.GetBytes(PemPkcs7(_pemBundleIntermediate, _root)));
        WriteFile("vendor-c-chain.crt", Encoding.ASCII.GetBytes(_pemFileIntermediate.ExportCertificatePem() + "\n" + _root.ExportCertificatePem()));
        WriteFile(Path.Combine("certificate-ca", "Vendor_Timestamping.p7b"), DerPkcs7(timestampingLeaf, _root));
        WriteFile(Path.Combine("certificate-ca", "corrupted.p7b"), Encoding.ASCII.GetBytes("not a certificate bundle"));
        WriteFile("notes.txt", Encoding.ASCII.GetBytes(_root.ExportCertificatePem()));

        var store = CreateStore();

        store.GetRoots().Select(c => c.Thumbprint).Should().Equal(_root.Thumbprint);
        store.GetIntermediates().Select(c => c.Thumbprint).Should().BeEquivalentTo(new[]
        {
            _derBundleIntermediate.Thumbprint,
            _pemBundleIntermediate.Thumbprint,
            _pemFileIntermediate.Thumbprint
        });
    }

    [Fact]
    public void ReadCertificates_Should_Read_Each_Supported_Encoding()
    {
        FileSystemTrustedCaStore.ReadCertificates(_root.Export(X509ContentType.Cert)).Should().ContainSingle();
        FileSystemTrustedCaStore.ReadCertificates(Encoding.ASCII.GetBytes(_root.ExportCertificatePem())).Should().ContainSingle();
        FileSystemTrustedCaStore.ReadCertificates(DerPkcs7(_derBundleIntermediate, _root)).Should().HaveCount(2);
        FileSystemTrustedCaStore.ReadCertificates(Encoding.ASCII.GetBytes(PemPkcs7(_pemBundleIntermediate, _root))).Should().HaveCount(2);
        FileSystemTrustedCaStore.ReadCertificates(Encoding.ASCII.GetBytes(_pemFileIntermediate.ExportCertificatePem() + "\n" + _root.ExportCertificatePem())).Should().HaveCount(2);
        FluentActions.Invoking(() => FileSystemTrustedCaStore.ReadCertificates(Encoding.ASCII.GetBytes("garbage")))
            .Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Leaf_Issued_By_Intermediate_Only_In_Pkcs7_Bundle_Should_Build_Chain_To_Trusted_Root()
    {
        using var signer = TestPki.IssueLeaf(_pemBundleIntermediate, "CN=Seller, OID.0.9.2342.19200300.100.1.1=MST:0312345678, C=VN", TestPki.ValidFrom, TestPki.ValidTo);
        using var signerPublic = TestPki.PublicOnly(signer);
        WriteFile("vn-root-ca.cer", _root.Export(X509ContentType.Cert));

        var withoutBundle = CreateValidator(CreateStore()).Validate(signerPublic, Array.Empty<X509Certificate2>(), SigningTime);
        withoutBundle.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(CertificateChainValidator.UnknownIssuerErrorCode);

        WriteFile(Path.Combine("certificate-ca", "VendorB.p7b"), Encoding.ASCII.GetBytes(PemPkcs7(_pemBundleIntermediate, _root)));

        var withBundle = CreateValidator(CreateStore()).Validate(signerPublic, Array.Empty<X509Certificate2>(), SigningTime);
        withBundle.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(CertificateChainValidator.RevocationNotCheckedErrorCode);
        withBundle.Details.Should().ContainKey("chain").WhoseValue.Should().Be("Seller -> Vendor PEM Bundle CA -> Test National Root CA");
    }

    public void Dispose()
    {
        _root.Dispose();
        _derBundleIntermediate.Dispose();
        _pemBundleIntermediate.Dispose();
        _pemFileIntermediate.Dispose();
        if (Directory.Exists(_storeDirectory))
        {
            Directory.Delete(_storeDirectory, recursive: true);
        }
    }

    private FileSystemTrustedCaStore CreateStore() =>
        new(Options.Create(new SignatureVerifierOptions { VnCaCertsPath = _storeDirectory }), NullLogger<FileSystemTrustedCaStore>.Instance);

    private static CertificateChainValidator CreateValidator(ITrustedCaStore store)
    {
        var options = Options.Create(new SignatureVerifierOptions
        {
            VnCaCertsPath = store.SourcePath,
            RevocationMode = X509RevocationMode.NoCheck,
            DisableCertificateDownloads = true
        });
        return new CertificateChainValidator(store, options, NullLogger<CertificateChainValidator>.Instance);
    }

    private void WriteFile(string relativePath, byte[] content)
    {
        var path = Path.Combine(_storeDirectory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    private static byte[] DerPkcs7(params X509Certificate2[] certificates)
    {
        var collection = new X509Certificate2Collection();
        foreach (var certificate in certificates)
        {
            collection.Add(TestPki.PublicOnly(certificate));
        }

        return collection.Export(X509ContentType.Pkcs7)!;
    }

    private static string PemPkcs7(params X509Certificate2[] certificates) =>
        new string(PemEncoding.Write("PKCS7", DerPkcs7(certificates))) + "\n";
}
