using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;

namespace EInvoiceAudit.IntegrationTests;

public class OwnerMaskingIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string SellerTaxCode = "056199000771";
    private const string MaskedSellerTaxCode = "056******771";
    private const string SellerName = "HỘ KINH DOANH CHE DỮ LIỆU";
    private const string CertCommonName = "CHE DỮ LIỆU";
    private const string InvoiceNumber = "00000771";

    private readonly ApiWebApplicationFactory _factory;

    public OwnerMaskingIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationTheory]
    [InlineData("")]
    [InlineData("/audit-history")]
    public async Task Owner_Should_Never_Receive_The_Full_12_Digit_Tax_Code(string path)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Owner Masking", (SellerTaxCode, SellerName));
        await tenant.SetMaskSensitiveFieldsForOwnerAsync(true);
        using var client = _factory.CreateClient();
        var accountantToken = await tenant.LoginAsync(client);
        var invoiceId = await UploadPairAsync(client, accountantToken);
        var owner = await tenant.AddUserAsync(UserRole.OWNER);
        var ownerToken = await UploadTestTenant.LoginAsync(client, owner.Email);
        var url = $"/api/v1/invoices/{invoiceId}{path}";

        var ownerBody = await GetAsync(client, ownerToken, url);
        var accountantBody = await GetAsync(client, accountantToken, url);

        accountantBody.Should().Contain(SellerTaxCode);
        ownerBody.Should().NotContain(SellerTaxCode);
        ownerBody.Should().Contain(MaskedSellerTaxCode);

        using var document = JsonDocument.Parse(ownerBody);
        var checks = path.Length == 0
            ? document.RootElement.GetProperty("auditChecks")
            : document.RootElement.GetProperty("runs")[0].GetProperty("checks");
        var crossCheck = checks.EnumerateArray().Single(c => c.GetProperty("checkCode").GetString() == "PDF_CROSSCHECK");
        using var details = JsonDocument.Parse(crossCheck.GetProperty("detailsJson").GetString()!);
        details.RootElement.GetProperty("pdfSellerTaxCode").GetString().Should().Be(MaskedSellerTaxCode);
        details.RootElement.GetProperty("xmlSellerTaxCode").GetString().Should().Be(MaskedSellerTaxCode);
        details.RootElement.GetProperty("pdfInvoiceNumber").GetString().Should().Be(InvoiceNumber);
    }

    private static async Task<Guid> UploadPairAsync(HttpClient client, string token)
    {
        var xml = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: "4201999771",
            certCommonName: CertCommonName,
            serialCode: "C26MOM",
            invoiceNumber: InvoiceNumber,
            issuer: TestPki.SharedRoot,
            dlhdonId: "OWNERMASK771",
            buyerTaxCode: "0105555555").XmlBytes;
        var pdf = InvoicePdfFactory.CreateTextPdf(new[]
        {
            SellerName,
            $"Mã số thuế: {SellerTaxCode}",
            "Ngày 25 tháng 11 năm 2026",
            "Ký hiệu: 2C26MOM",
            $"Số: {InvoiceNumber}",
            "Cộng tiền bán hàng hóa, dịch vụ: 300.000",
            "Mã tra cứu: OWNERMASK771"
        });

        var uploaded = await UploadTestTenant.UploadXmlAsync(client, token, "owner-masking.xml", xml);
        var invoiceId = uploaded.Processed.Should().ContainSingle().Which.InvoiceId;
        var paired = await UploadTestTenant.UploadXmlAsync(client, token, "owner-masking.pdf", pdf);
        paired.Processed.Should().ContainSingle().Which.InvoiceId.Should().Be(invoiceId);
        return invoiceId;
    }

    private static async Task<string> GetAsync(HttpClient client, string token, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }
}
