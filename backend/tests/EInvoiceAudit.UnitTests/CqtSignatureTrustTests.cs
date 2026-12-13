using System.Security.Cryptography.X509Certificates;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public sealed class CqtSignatureTrustTests : IDisposable
{
    private const string FakeMccqt = "00FAKEFAKEFAKEFAKEFAKEFAKE";
    private const string GenuineCqtRootName = "CN=Test VGCA Root CA, O=Ban Cơ yếu Chính phủ, C=VN";

    private readonly XmlInvoiceParser _parser = new();
    private readonly List<X509Certificate2> _owned = new();
    private readonly X509Certificate2 _sellerRoot;
    private readonly X509Certificate2 _genuineCqtRoot;

    public CqtSignatureTrustTests()
    {
        _sellerRoot = Track(TestPki.CreateRoot("CN=Test Seller Commercial CA, O=Test CA, C=VN"));
        _genuineCqtRoot = Track(TestPki.CreateRoot(GenuineCqtRootName));
    }

    public void Dispose()
    {
        foreach (var certificate in _owned)
        {
            certificate.Dispose();
        }
    }

    [Fact]
    public void Self_Signed_Tong_Cuc_Thue_Certificate_With_Fake_Mccqt_Must_Fail_When_Cqt_Store_Is_Empty()
    {
        var forger = Track(TestPki.CreateRoot(SignedInvoiceXmlFactory.TaxAuthoritySubject));
        var forged = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(SellerSignedUncodedInvoice(), forger, mccqt: FakeMccqt);

        var (invoice, result) = Verify(forged, cqtRoots: Array.Empty<X509Certificate2>());

        invoice.Mccqt.Should().Be(FakeMccqt);
        invoice.HasTaxAuthoritySignature.Should().BeTrue();
        AssertSignatureFail(result, CqtCertificateValidator.SelfSignedErrorCode);
    }

    [Fact]
    public void Self_Signed_Tong_Cuc_Thue_Certificate_With_Fake_Mccqt_Must_Fail_When_Genuine_Cqt_Root_Is_Configured()
    {
        var forger = Track(TestPki.CreateRoot(SignedInvoiceXmlFactory.TaxAuthoritySubject));
        var forged = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(SellerSignedUncodedInvoice(), forger, mccqt: FakeMccqt);

        var (_, result) = Verify(forged, cqtRoots: new[] { _genuineCqtRoot });

        AssertSignatureFail(result, CqtCertificateValidator.SelfSignedErrorCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tong_Cuc_Thue_Leaf_Issued_By_Embedded_Forged_Self_Signed_Root_Must_Fail(bool genuineCqtRootConfigured)
    {
        var forgedRoot = Track(TestPki.CreateRoot("CN=Tổng cục Thuế Root CA, O=Bộ Tài chính, C=VN"));
        var forgedLeaf = Track(TestPki.IssueLeaf(forgedRoot, SignedInvoiceXmlFactory.TaxAuthoritySubject, TestPki.ValidFrom, TestPki.ValidTo));
        var forged = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(
            SellerSignedUncodedInvoice(), forgedLeaf, new[] { forgedRoot }, FakeMccqt);

        var (_, result) = Verify(forged, cqtRoots: genuineCqtRootConfigured ? new[] { _genuineCqtRoot } : Array.Empty<X509Certificate2>());

        AssertSignatureFail(result, CqtCertificateValidator.UntrustedErrorCode);
        result.Signature.Details.Should().ContainKey("untrustedRoot").WhoseValue.Should().Contain("Tổng cục Thuế Root CA");
    }

    [Fact]
    public void Forged_Root_Copying_The_Genuine_Cqt_Root_Name_Must_Fail_As_Issuer_Mismatch()
    {
        var impostorRoot = Track(TestPki.CreateRoot(GenuineCqtRootName));
        var impostorLeaf = Track(TestPki.IssueLeaf(impostorRoot, SignedInvoiceXmlFactory.TaxAuthoritySubject, TestPki.ValidFrom, TestPki.ValidTo));
        var forged = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(
            SellerSignedUncodedInvoice(), impostorLeaf, new[] { impostorRoot }, FakeMccqt);

        var (_, result) = Verify(forged, cqtRoots: new[] { _genuineCqtRoot });

        AssertSignatureFail(result, CqtCertificateValidator.IssuerMismatchErrorCode);
    }

    [Fact]
    public void Cqt_Certificate_Issued_By_Seller_Commercial_Ca_Must_Not_Pass_Even_Though_That_Ca_Is_Trusted_For_Sellers()
    {
        var sellerCaIssuedCqt = Track(TestPki.IssueLeaf(_sellerRoot, SignedInvoiceXmlFactory.TaxAuthoritySubject, TestPki.ValidFrom, TestPki.ValidTo));
        var withoutRoot = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(SellerSignedUncodedInvoice(), sellerCaIssuedCqt, mccqt: FakeMccqt);
        var withRoot = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(
            SellerSignedUncodedInvoice(), sellerCaIssuedCqt, new[] { _sellerRoot }, FakeMccqt);

        var (_, emptyStore) = Verify(withoutRoot, cqtRoots: Array.Empty<X509Certificate2>());
        var (_, configuredStore) = Verify(withoutRoot, cqtRoots: new[] { _genuineCqtRoot });
        var (_, embeddedSellerRoot) = Verify(withRoot, cqtRoots: new[] { _genuineCqtRoot });

        emptyStore.CaChain.Status.Should().NotBe(AuditCheckStatus.FAIL);
        AssertSignatureWarning(emptyStore, CqtCertificateValidator.NoTrustAnchorsReason);
        AssertSignatureWarning(configuredStore, CqtCertificateValidator.IssuerNotInStoreReason);
        AssertSignatureFail(embeddedSellerRoot, CqtCertificateValidator.UntrustedErrorCode);
    }

    [Fact]
    public void Cqt_Certificate_From_A_Valid_Intermediate_Without_Vgca_Root_In_Store_Should_Warn_With_Reason_Not_Pass()
    {
        var cqtIntermediate = Track(TestPki.IssueIntermediate(_genuineCqtRoot, "CN=Test Cục Chứng thực số, O=Ban Cơ yếu Chính phủ, C=VN"));
        var cqtLeaf = Track(TestPki.IssueLeaf(cqtIntermediate, SignedInvoiceXmlFactory.TaxAuthoritySubject, TestPki.ValidFrom, TestPki.ValidTo));
        var xml = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(
            SellerSignedUncodedInvoice(), cqtLeaf, new[] { cqtIntermediate }, "00ABCDEF0123456789ABCDEF0123456789");

        var (_, result) = Verify(xml, cqtRoots: Array.Empty<X509Certificate2>());

        AssertSignatureWarning(result, CqtCertificateValidator.NoTrustAnchorsReason);
        result.Signature.Message.Should().Contain("CQT_CA_CERTS_PATH");
        XmlAuditEngine.ComputeOverallStatus(result.Checks).Should().NotBe(AuditStatus.VERIFIED);
    }

    [Fact]
    public void Cqt_Certificate_Chaining_To_Configured_Cqt_Root_Through_Embedded_Intermediate_Should_Pass()
    {
        var cqtIntermediate = Track(TestPki.IssueIntermediate(_genuineCqtRoot, "CN=Test Cục Chứng thực số, O=Ban Cơ yếu Chính phủ, C=VN"));
        var cqtLeaf = Track(TestPki.IssueLeaf(cqtIntermediate, SignedInvoiceXmlFactory.TaxAuthoritySubject, TestPki.ValidFrom, TestPki.ValidTo));
        var xml = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(
            SellerSignedUncodedInvoice(), cqtLeaf, new[] { cqtIntermediate }, "00ABCDEF0123456789ABCDEF0123456789");

        var (_, result) = Verify(xml, cqtRoots: new[] { _genuineCqtRoot });

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.Signature.Details.Should().ContainKey("cqtSignature").WhoseValue.Should().Be("VALID");
        result.Signature.Details.Should().ContainKey("cqtCertificateTrust").WhoseValue.Should().Be(CqtCertificateValidator.TrustedCode);
        result.Signature.Details.Should().ContainKey("cqtRevocationCheck").WhoseValue.Should().Be(CertificateChainValidator.RevocationCheckDisabled);
        result.Signature.Details.Should().ContainKey("cqtChain").WhoseValue.Should().Contain("Test VGCA Root CA");
        result.Notes.Should().NotContain(n => n.StartsWith("CQT_CERT", StringComparison.Ordinal) || n == CqtCertificateValidator.TrustAnchorMissingErrorCode);
    }

    [Theory]
    [InlineData("CN=Tổng cục Thuế, O=Bộ Tài chính, C=VN")]
    [InlineData("CN=TONG CUC THUE, O=BO TAI CHINH, C=VN")]
    [InlineData("CN=Cục Thuế tỉnh Khánh Hòa, O=Bộ Tài chính, C=VN")]
    [InlineData("CN=Hệ thống hóa đơn điện tử, O=Cục Thuế, C=VN")]
    public void Trusted_Cqt_Chain_Issued_To_The_Tax_Authority_Should_Pass(string subject)
    {
        var cqtLeaf = Track(TestPki.IssueLeaf(_genuineCqtRoot, subject, TestPki.ValidFrom, TestPki.ValidTo));
        var xml = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(
            SellerSignedUncodedInvoice(), cqtLeaf, mccqt: "00ABCDEF0123456789ABCDEF0123456789");

        var (_, result) = Verify(xml, cqtRoots: new[] { _genuineCqtRoot });

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.Signature.Details.Should().ContainKey("cqtCertificateTrust").WhoseValue.Should().Be(CqtCertificateValidator.TrustedCode);
    }

    [Theory]
    [InlineData("CN=Cục Hải quan, O=Bộ Tài chính, C=VN")]
    [InlineData("CN=Công ty TNHH Thuế Việt, O=Công ty TNHH Thuế Việt, C=VN")]
    public void Trusted_Cqt_Chain_Issued_To_Another_Agency_Must_Fail_Identity(string subject)
    {
        var otherLeaf = Track(TestPki.IssueLeaf(_genuineCqtRoot, subject, TestPki.ValidFrom, TestPki.ValidTo));
        var xml = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(SellerSignedUncodedInvoice(), otherLeaf, mccqt: FakeMccqt);

        var (_, result) = Verify(xml, cqtRoots: new[] { _genuineCqtRoot });

        AssertSignatureFail(result, CqtCertificateValidator.IdentityMismatchErrorCode);
    }

    [Fact]
    public void Configured_Cqt_Signer_Names_Replace_The_Default_Identity()
    {
        var options = CreateOptions(new[] { "Cơ quan thuế thử nghiệm" });
        var validator = TestCqtValidator.Create(options, new[] { _genuineCqtRoot });
        var custom = Track(TestPki.IssueLeaf(_genuineCqtRoot, "CN=CO QUAN THUE THU NGHIEM, C=VN", TestPki.ValidFrom, TestPki.ValidTo));
        var defaultName = Track(TestPki.IssueLeaf(_genuineCqtRoot, SignedInvoiceXmlFactory.TaxAuthoritySubject, TestPki.ValidFrom, TestPki.ValidTo));

        validator.Validate(custom, Array.Empty<X509Certificate2>(), null).Status.Should().Be(AuditCheckStatus.PASS);
        validator.Validate(defaultName, Array.Empty<X509Certificate2>(), null).Code
            .Should().Be(CqtCertificateValidator.IdentityMismatchErrorCode);
    }

    [Fact]
    public void Tampering_Dlhdon_After_A_Trusted_Cqt_Signature_Must_Still_Fail()
    {
        var cqtLeaf = Track(TestPki.IssueLeaf(_genuineCqtRoot, SignedInvoiceXmlFactory.TaxAuthoritySubject, TestPki.ValidFrom, TestPki.ValidTo));
        var xml = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(
            SellerSignedUncodedInvoice(), cqtLeaf, mccqt: "00ABCDEF0123456789ABCDEF0123456789");
        var tampered = System.Text.Encoding.UTF8.GetBytes(
            System.Text.Encoding.UTF8.GetString(xml).Replace("<TgTTTBSo>300000.000000</TgTTTBSo>", "<TgTTTBSo>900000.000000</TgTTTBSo>"));

        var (_, result) = Verify(tampered, cqtRoots: new[] { _genuineCqtRoot });

        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
    }

    private byte[] SellerSignedUncodedInvoice() =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: "1",
            serialCode: "C26TAA",
            mccqt: null,
            includeCqtSignature: false,
            issuer: _sellerRoot).XmlBytes;

    private (ParsedInvoice Invoice, SignatureVerificationResult Result) Verify(byte[] xml, IReadOnlyList<X509Certificate2> cqtRoots)
    {
        var invoice = _parser.Parse(xml);
        var options = CreateOptions();
        var chainValidator = new CertificateChainValidator(
            new SellerTrustStore(TestPki.PublicOnly(_sellerRoot)),
            options,
            NullLogger<CertificateChainValidator>.Instance);
        var verifier = new XmlSignatureVerifier(
            chainValidator,
            TestCqtValidator.Create(options, cqtRoots.Select(TestPki.PublicOnly).ToList()),
            options,
            NullLogger<XmlSignatureVerifier>.Instance);
        return (invoice, verifier.Verify(xml, invoice, SignatureVerificationContext.Empty));
    }

    private static IOptions<SignatureVerifierOptions> CreateOptions(IReadOnlyList<string>? signerNames = null)
    {
        var options = new SignatureVerifierOptions
        {
            VnCaCertsPath = "in-memory",
            CqtCaCertsPath = TestCqtValidator.InMemoryCqtStorePath,
            RevocationMode = X509RevocationMode.NoCheck,
            DisableCertificateDownloads = true
        };
        if (signerNames is not null)
        {
            options.CqtSignerNames = signerNames;
        }

        return Options.Create(options);
    }

    private static void AssertSignatureFail(SignatureVerificationResult result, string errorCode)
    {
        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Signature.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(errorCode);
        result.Signature.Details.Should().ContainKey("cqtCertificateTrust").WhoseValue.Should().Be(errorCode);
        result.Signature.Details.Should().ContainKey("sellerSignature").WhoseValue.Should().Be("VALID");
        result.Signature.Message.Should().NotContain("signatures are valid");
        result.Notes.Should().Contain(errorCode);
        XmlAuditEngine.ComputeOverallStatus(result.Checks).Should().Be(AuditStatus.INVALID);
    }

    private static void AssertSignatureWarning(SignatureVerificationResult result, string reason)
    {
        result.Signature.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CqtCertificateValidator.TrustAnchorMissingErrorCode);
        result.Signature.Details.Should().ContainKey("reason").WhoseValue.Should().Be(reason);
        result.Notes.Should().Contain(CqtCertificateValidator.TrustAnchorMissingErrorCode);
    }

    private X509Certificate2 Track(X509Certificate2 certificate)
    {
        _owned.Add(certificate);
        return certificate;
    }

    private sealed class SellerTrustStore : ITrustedCaStore
    {
        private readonly IReadOnlyList<X509Certificate2> _roots;

        public SellerTrustStore(X509Certificate2 root) => _roots = new[] { root };

        public string SourcePath => "in-memory-seller-ca";
        public IReadOnlyList<X509Certificate2> GetRoots() => _roots;
        public IReadOnlyList<X509Certificate2> GetIntermediates() => Array.Empty<X509Certificate2>();
    }
}
