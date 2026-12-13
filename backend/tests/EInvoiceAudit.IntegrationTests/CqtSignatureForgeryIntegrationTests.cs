using System.Security.Cryptography.X509Certificates;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;

namespace EInvoiceAudit.IntegrationTests;

public class CqtSignatureForgeryIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string SellerTaxCode = "0104444444";
    private const string SellerName = "CÔNG TY TNHH HÓA ĐƠN CÓ MÃ";
    private const string FakeMccqt = "00FAKEFAKEFAKEFAKEFAKEFAKE";
    private const string GenuineMccqt = "00ABCDEF0123456789ABCDEF0123456789";

    private readonly ApiWebApplicationFactory _factory;

    public CqtSignatureForgeryIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Upload_With_Fake_Mccqt_And_Self_Signed_Tong_Cuc_Thue_Signature_Should_Be_Stored_As_Invalid()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Cqt Forgery", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        using var forger = TestPki.CreateRoot(SignedInvoiceXmlFactory.TaxAuthoritySubject);

        var forged = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(
            SellerSignedCodedInvoice("00000301"), forger, mccqt: FakeMccqt, dlhdonId: DlhdonId("00000301"));
        var response = await UploadTestTenant.UploadXmlAsync(client, token, "1C26TAA_00000301.xml", forged);

        response.Processed.Should().ContainSingle();
        var invoiceId = response.Processed[0].InvoiceId;
        (await tenant.LoadInvoiceAsync(invoiceId)).AuditStatus.Should().Be(AuditStatus.INVALID);

        var signature = await tenant.LoadLatestCheckAsync(invoiceId, AuditCheckCode.SIGNATURE);
        signature.Status.Should().Be(AuditCheckStatus.FAIL);
        var details = UploadTestTenant.ReadDetails(signature);
        details["sellerSignature"].Should().Be("VALID");
        details["errorCode"].Should().Be(CqtCertificateValidator.SelfSignedErrorCode);
        details["cqtCertificateTrust"].Should().Be(CqtCertificateValidator.SelfSignedErrorCode);
        details["mccqtPresent"].Should().Be("true");
    }

    [IntegrationFact]
    public async Task Upload_With_Cqt_Certificate_From_Seller_Trusted_Ca_Should_Fail_Because_Cqt_Store_Is_Separate()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Cqt Forgery", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        using var sellerCaIssuedCqt = TestPki.IssueLeaf(
            TestPki.SharedRoot, SignedInvoiceXmlFactory.TaxAuthoritySubject, TestPki.ValidFrom, TestPki.ValidTo);

        var forged = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(
            SellerSignedCodedInvoice("00000302"),
            sellerCaIssuedCqt,
            new[] { TestPki.SharedRoot },
            FakeMccqt,
            DlhdonId("00000302"));
        var response = await UploadTestTenant.UploadXmlAsync(client, token, "1C26TAA_00000302.xml", forged);

        var invoiceId = response.Processed.Should().ContainSingle().Subject.InvoiceId;
        var signature = await tenant.LoadLatestCheckAsync(invoiceId, AuditCheckCode.SIGNATURE);
        signature.Status.Should().Be(AuditCheckStatus.FAIL);
        var details = UploadTestTenant.ReadDetails(signature);
        details["errorCode"].Should().Be(CqtCertificateValidator.UntrustedErrorCode);
        details["untrustedRoot"].Should().Contain("EInvoiceAudit Test Root CA");

        var caChain = await tenant.LoadLatestCheckAsync(invoiceId, AuditCheckCode.CA_CHAIN);
        caChain.Status.Should().NotBe(AuditCheckStatus.FAIL);
    }

    [IntegrationFact]
    public async Task Upload_With_Cqt_Signature_Chaining_To_Configured_Cqt_Root_Should_Pass_Signature()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Cqt Forgery", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        using var cqtCertificate = TestPki.IssueLeaf(
            TestPki.SharedCqtRoot, SignedInvoiceXmlFactory.TaxAuthoritySubject, TestPki.ValidFrom, TestPki.ValidTo);

        var genuine = SignedInvoiceXmlFactory.AddTaxAuthoritySignature(
            SellerSignedCodedInvoice("00000303"),
            cqtCertificate,
            Array.Empty<X509Certificate2>(),
            GenuineMccqt,
            DlhdonId("00000303"));
        var response = await UploadTestTenant.UploadXmlAsync(client, token, "1C26TAA_00000303.xml", genuine);

        var invoiceId = response.Processed.Should().ContainSingle().Subject.InvoiceId;
        var signature = await tenant.LoadLatestCheckAsync(invoiceId, AuditCheckCode.SIGNATURE);
        signature.Status.Should().Be(AuditCheckStatus.PASS);
        var details = UploadTestTenant.ReadDetails(signature);
        details["cqtSignature"].Should().Be("VALID");
        details["cqtCertificateTrust"].Should().Be(CqtCertificateValidator.TrustedCode);
        details["cqtChain"].Should().Contain("EInvoiceAudit Test CQT Root CA");
        details.Should().NotContainKey("errorCode");
    }

    private static string DlhdonId(string invoiceNumber) => $"CQT1C26TAA{invoiceNumber}";

    private static byte[] SellerSignedCodedInvoice(string invoiceNumber) =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: SellerTaxCode,
            certCommonName: SellerName,
            templateCode: "1",
            serialCode: "C26TAA",
            invoiceNumber: invoiceNumber,
            mccqt: null,
            includeCqtSignature: false,
            issuer: TestPki.SharedRoot,
            dlhdonId: DlhdonId(invoiceNumber)).XmlBytes;
}
