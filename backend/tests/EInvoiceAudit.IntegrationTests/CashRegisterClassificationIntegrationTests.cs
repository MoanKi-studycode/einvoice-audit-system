using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;

namespace EInvoiceAudit.IntegrationTests;

public class CashRegisterClassificationIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string SellerTaxCode = "0106666666";
    private const string SellerName = "CÔNG TY BÁN LẺ MÁY TÍNH TIỀN";

    private readonly ApiWebApplicationFactory _factory;

    public CashRegisterClassificationIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Coded_Sales_Invoice_Template_2_Without_Cqt_Signature_Should_Be_Stored_As_Invalid_Not_Cash_Register()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Cash Register", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);

        var xml = CreateInvoiceXml("2", "C26TAA", "00000101", mccqt: null);
        var response = await UploadTestTenant.UploadXmlAsync(client, token, "2C26TAA_00000101.xml", xml);

        response.Processed.Should().ContainSingle();
        var invoiceId = response.Processed[0].InvoiceId;
        var invoice = await tenant.LoadInvoiceAsync(invoiceId);
        invoice.TemplateCode.Should().Be("2");
        invoice.SerialCode.Should().Be("C26TAA");
        invoice.AuditStatus.Should().Be(AuditStatus.INVALID);

        var signature = await tenant.LoadLatestCheckAsync(invoiceId, AuditCheckCode.SIGNATURE);
        signature.Status.Should().Be(AuditCheckStatus.FAIL);
        var details = UploadTestTenant.ReadDetails(signature);
        details["isCashRegister"].Should().Be("false");
        details["cqtSignature"].Should().Be("NOT_PRESENT");
        details["errorCode"].Should().Be(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
    }

    [IntegrationFact]
    public async Task Vat_Cash_Register_Invoice_Template_1_With_M1_Mccqt_Should_Pass_Signature_Without_False_Cqt_Warning()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Cash Register", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);

        var xml = CreateInvoiceXml("1", "C26MAA", "00000202", mccqt: "M1-26-76AH1-00003000202");
        var response = await UploadTestTenant.UploadXmlAsync(client, token, "1C26MAA_00000202.xml", xml);

        response.Processed.Should().ContainSingle();
        var invoiceId = response.Processed[0].InvoiceId;
        var invoice = await tenant.LoadInvoiceAsync(invoiceId);
        invoice.TemplateCode.Should().Be("1");
        invoice.SerialCode.Should().Be("C26MAA");
        invoice.AuditStatus.Should().NotBe(AuditStatus.INVALID);

        var signature = await tenant.LoadLatestCheckAsync(invoiceId, AuditCheckCode.SIGNATURE);
        signature.Status.Should().Be(AuditCheckStatus.PASS);
        var details = UploadTestTenant.ReadDetails(signature);
        details["isCashRegister"].Should().Be("true");
        details["cqtSignature"].Should().Be("NOT_REQUIRED_CASH_REGISTER");
        details.Should().NotContainKey("errorCode");
        signature.DetailsJson.Should().NotContain(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
    }

    private static byte[] CreateInvoiceXml(string templateCode, string serialCode, string invoiceNumber, string? mccqt) =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: SellerTaxCode,
            certCommonName: SellerName,
            templateCode: templateCode,
            serialCode: serialCode,
            invoiceNumber: invoiceNumber,
            mccqt: mccqt,
            includeCqtSignature: false,
            issuer: TestPki.SharedRoot,
            dlhdonId: $"CR{templateCode}{serialCode}{invoiceNumber}").XmlBytes;
}
