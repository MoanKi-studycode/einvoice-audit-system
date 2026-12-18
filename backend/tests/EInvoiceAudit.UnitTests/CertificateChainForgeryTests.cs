using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public sealed class CertificateChainForgeryTests : IDisposable
{
    private const string NationalRootName = "CN=Vietnam National Root CA, O=Ministry of Information and Communications, C=VN";
    private const string ViettelCaName = "CN=Viettel-CA SHA2, O=Viettel Group, C=VN";
    private const string SellerName = "CN=CONG TY TNHH BAN HANG, OID.0.9.2342.19200300.100.1.1=MST:0312345678, C=VN";
    private static readonly DateTimeOffset SigningTime = new(2026, 6, 1, 3, 0, 0, TimeSpan.Zero);

    private readonly X509Certificate2 _trustedRoot = TestPki.CreateRoot(NationalRootName);
    private readonly X509Certificate2 _trustedViettelCa;
    private readonly List<X509Certificate2> _disposables = new();

    public CertificateChainForgeryTests()
    {
        _trustedViettelCa = TestPki.IssueIntermediate(_trustedRoot, ViettelCaName);
    }

    [Fact]
    public void Self_Signed_Root_Named_Like_Viettel_Ca_Signing_The_Seller_Should_Fail_Issuer_Mismatch()
    {
        var forgedViettel = Track(TestPki.CreateRoot(ViettelCaName));
        var signer = IssueSigner(forgedViettel);

        var result = Validate(signer);

        AssertFail(result, CertificateChainValidator.IssuerMismatchErrorCode);
        result.Details!["claimedIssuer"].Should().Contain("Viettel-CA SHA2");
        result.Details["trustedCaThumbprint"].Should().Be(_trustedViettelCa.Thumbprint);
    }

    [Fact]
    public void Forged_Viettel_Ca_Embedded_In_X509Data_Should_Fail_Issuer_Mismatch()
    {
        var forgedViettel = Track(TestPki.CreateRoot(ViettelCaName));
        var signer = IssueSigner(forgedViettel);

        var result = Validate(signer, TestPki.PublicOnly(forgedViettel));

        AssertFail(result, CertificateChainValidator.IssuerMismatchErrorCode);
    }

    [Fact]
    public void Forged_National_Root_With_Same_Name_But_Different_Key_Should_Fail_Issuer_Mismatch()
    {
        var forgedRoot = Track(TestPki.CreateRoot(NationalRootName));
        var forgedViettel = Track(TestPki.IssueIntermediate(forgedRoot, ViettelCaName));
        var signer = IssueSigner(forgedViettel);

        var result = Validate(signer, TestPki.PublicOnly(forgedViettel), TestPki.PublicOnly(forgedRoot));

        AssertFail(result, CertificateChainValidator.IssuerMismatchErrorCode);
    }

    [Theory]
    [InlineData("CN=viettel-ca  sha2, O=VIETTEL GROUP, C=VN")]
    [InlineData("CN=Viettel-CA SHA2 , O=Viettel  Group, C=VN")]
    public void Forged_Ca_Name_With_Different_Case_Or_Spacing_Should_Still_Fail_Issuer_Mismatch(string forgedName)
    {
        var forgedViettel = Track(TestPki.CreateRoot(forgedName));
        var signer = IssueSigner(forgedViettel);

        var result = Validate(signer);

        AssertFail(result, CertificateChainValidator.IssuerMismatchErrorCode);
    }

    [Fact]
    public void Forged_Ca_Name_Encoded_As_Utf8String_In_Another_Rdn_Order_Should_Still_Fail_Issuer_Mismatch()
    {
        var builder = new X500DistinguishedNameBuilder();
        builder.AddCountryOrRegion("VN");
        builder.AddOrganizationName("Viettel Group");
        builder.AddCommonName("Viettel-CA SHA2");
        var utf8Name = builder.Build();
        utf8Name.RawData.Should().NotEqual(_trustedViettelCa.SubjectName.RawData);
        ReadCommonNameTag(utf8Name).Should().Be(UniversalTagNumber.UTF8String);

        var forgedViettel = Track(CreateSelfSignedRoot(utf8Name));
        var signer = IssueSigner(forgedViettel);

        var result = Validate(signer);

        AssertFail(result, CertificateChainValidator.IssuerMismatchErrorCode);
    }

    [Fact]
    public void Chain_Ending_At_Embedded_Unknown_Self_Signed_Root_Should_Fail_Untrusted_Root()
    {
        var attackerRoot = Track(TestPki.CreateRoot("CN=Trusted Invoice Root CA, O=Attacker, C=VN"));
        var signer = IssueSigner(attackerRoot);

        var result = Validate(signer, TestPki.PublicOnly(attackerRoot));

        AssertFail(result, CertificateChainValidator.UntrustedRootErrorCode);
        result.Details!["untrustedRoot"].Should().Contain("Trusted Invoice Root CA");
    }

    [Fact]
    public void Self_Signed_Seller_Certificate_Should_Fail_Untrusted_Root()
    {
        var selfSigned = Track(TestPki.CreateRoot(SellerName));

        var result = Validate(TestPki.PublicOnly(selfSigned));

        AssertFail(result, CertificateChainValidator.UntrustedRootErrorCode);
    }

    [Fact]
    public void Unknown_Issuer_With_The_Common_Name_Of_A_Trusted_Ca_Should_Be_Pointed_Out()
    {
        var commonName = _trustedRoot.GetNameInfo(X509NameType.SimpleName, false);
        var lookalike = Track(TestPki.CreateRoot($"CN={commonName.ToLowerInvariant()}, O=Attacker, C=VN"));
        var signer = IssueSigner(lookalike);

        var result = Validate(signer);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(CertificateChainValidator.UnknownIssuerErrorCode);
        result.Details.Should().ContainKey("unknownIssuer").WhoseValue.Should().Contain("O=Attacker");
        result.Details.Should().ContainKey("similarTrustedCa").WhoseValue.Should().Be(_trustedRoot.Subject);
    }

    [Fact]
    public void Intermediate_Missing_From_Store_With_Unknown_Name_Should_Warn_Unknown_Issuer()
    {
        var unknownVendorCa = Track(TestPki.IssueIntermediate(_trustedRoot, "CN=NewVendor-CA SHA256, O=NewVendor, C=VN"));
        var signer = IssueSigner(unknownVendorCa);

        var result = Validate(signer);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(CertificateChainValidator.UnknownIssuerErrorCode);
        result.Details.Should().ContainKey("unknownIssuer").WhoseValue.Should().Contain("NewVendor-CA SHA256");
        result.Details.Should().NotContainKey("similarTrustedCa");
    }

    [Fact]
    public void Genuine_Chain_Through_Trusted_Viettel_Ca_Should_Be_Trusted()
    {
        var signer = IssueSigner(_trustedViettelCa);

        var result = Validate(signer);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(CertificateChainValidator.RevocationNotCheckedErrorCode);
        result.Details!["chain"].Should().Be("CONG TY TNHH BAN HANG -> Viettel-CA SHA2 -> Vietnam National Root CA");
    }

    [Fact]
    public void Invoice_Signed_Under_Forged_Viettel_Ca_Should_Be_Invalid_Overall()
    {
        var forgedViettel = Track(TestPki.CreateRoot(ViettelCaName));
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(issuer: forgedViettel);
        var parser = new XmlInvoiceParser();
        var invoice = parser.Parse(generated.XmlBytes);
        var verifier = new XmlSignatureVerifier(CreateValidator(), TestCqtValidator.Create(Options()), Options(), NullLogger<XmlSignatureVerifier>.Instance);

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.CaChain.Status.Should().Be(AuditCheckStatus.FAIL);
        result.CaChain.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(CertificateChainValidator.IssuerMismatchErrorCode);
        XmlAuditEngine.ComputeOverallStatus(result.Checks).Should().Be(AuditStatus.INVALID);
    }

    [Fact]
    public void NormalizeDistinguishedName_Should_Ignore_Case_Spacing_Rdn_Order_And_String_Encoding()
    {
        var builder = new X500DistinguishedNameBuilder();
        builder.AddCountryOrRegion("VN");
        builder.AddOrganizationName("viettel   group");
        builder.AddCommonName("VIETTEL-CA SHA2");

        CertificateChainValidator.NormalizeDistinguishedName(builder.Build())
            .Should().Be(CertificateChainValidator.NormalizeDistinguishedName(_trustedViettelCa.SubjectName));
        CertificateChainValidator.NormalizeDistinguishedName(new X500DistinguishedName("CN=Viettel-CA SHA3, O=Viettel Group, C=VN"))
            .Should().NotBe(CertificateChainValidator.NormalizeDistinguishedName(_trustedViettelCa.SubjectName));
    }

    public void Dispose()
    {
        _trustedRoot.Dispose();
        _trustedViettelCa.Dispose();
        foreach (var certificate in _disposables)
        {
            certificate.Dispose();
        }
    }

    private X509Certificate2 IssueSigner(X509Certificate2 issuer) =>
        Track(TestPki.PublicOnly(Track(TestPki.IssueLeaf(issuer, SellerName, TestPki.ValidFrom, TestPki.ValidTo))));

    private X509Certificate2 Track(X509Certificate2 certificate)
    {
        _disposables.Add(certificate);
        return certificate;
    }

    private AuditCheckResult Validate(X509Certificate2 signer, params X509Certificate2[] embedded) =>
        CreateValidator().Validate(signer, embedded.Select(Track).ToList(), SigningTime);

    private CertificateChainValidator CreateValidator() =>
        new(new InMemoryTrustedCaStore(
                new[] { TestPki.PublicOnly(_trustedRoot) },
                new[] { TestPki.PublicOnly(_trustedViettelCa) }),
            Options(),
            NullLogger<CertificateChainValidator>.Instance);

    private static IOptions<SignatureVerifierOptions> Options() =>
        Microsoft.Extensions.Options.Options.Create(new SignatureVerifierOptions
        {
            VnCaCertsPath = "in-memory-forgery-test-ca",
            RevocationMode = X509RevocationMode.NoCheck,
            DisableCertificateDownloads = true
        });

    private static void AssertFail(AuditCheckResult result, string expectedErrorCode)
    {
        result.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(expectedErrorCode);
        XmlAuditEngine.ComputeOverallStatus(new[] { result }).Should().Be(AuditStatus.INVALID);
    }

    private static X509Certificate2 CreateSelfSignedRoot(X500DistinguishedName subject)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var created = request.CreateSelfSigned(TestPki.ValidFrom, TestPki.ValidTo);
        return new X509Certificate2(created.Export(X509ContentType.Pkcs12), (string?)null, X509KeyStorageFlags.Exportable);
    }

    private static UniversalTagNumber ReadCommonNameTag(X500DistinguishedName name)
    {
        var reader = new AsnReader(name.RawData, AsnEncodingRules.DER).ReadSequence();
        while (reader.HasData)
        {
            var attribute = reader.ReadSetOf().ReadSequence();
            var oid = attribute.ReadObjectIdentifier();
            var tag = attribute.PeekTag();
            if (oid == "2.5.4.3")
            {
                return (UniversalTagNumber)tag.TagValue;
            }
        }

        throw new InvalidOperationException("Common name not found.");
    }

    private sealed class InMemoryTrustedCaStore : ITrustedCaStore
    {
        private readonly IReadOnlyList<X509Certificate2> _roots;
        private readonly IReadOnlyList<X509Certificate2> _intermediates;

        public InMemoryTrustedCaStore(IReadOnlyList<X509Certificate2> roots, IReadOnlyList<X509Certificate2> intermediates)
        {
            _roots = roots;
            _intermediates = intermediates;
        }

        public string SourcePath => "in-memory-forgery-test-ca";
        public IReadOnlyList<X509Certificate2> GetRoots() => _roots;
        public IReadOnlyList<X509Certificate2> GetIntermediates() => _intermediates;
    }
}
