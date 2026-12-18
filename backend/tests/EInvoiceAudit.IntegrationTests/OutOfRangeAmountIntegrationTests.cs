using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class OutOfRangeAmountIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string SellerTaxCode = "0312345662";
    private const string SellerName = "CÔNG TY TNHH SỐ QUÁ LỚN";
    private const string Digits25 = "9999999999999999999999999";
    private const string Digits40 = "9999999999999999999999999999999999999999";

    private readonly ApiWebApplicationFactory _factory;

    public OutOfRangeAmountIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationTheory]
    [InlineData("<TgTTTBSo>300000.000000<", "<TgTTTBSo>" + Digits25 + "<")]
    [InlineData("<TgTTTBSo>300000.000000<", "<TgTTTBSo>1E+20<")]
    [InlineData("<TgTTTBSo>300000.000000<", "<TgTTTBSo>" + Digits40 + "<")]
    [InlineData("<TgTTTBSo>300000.000000<", "<TgTTTBSo>9999999999999999.999<")]
    [InlineData("<SLuong>1.000000<", "<SLuong>9999999999999999999999999999<")]
    [InlineData("<SLuong>1.000000<", "<SLuong>1000000000000<")]
    [InlineData("<DGia>300000.000000<", "<DGia>-" + Digits25 + "<")]
    [InlineData("<TGia>1.00<", "<TGia>" + Digits25 + "<")]
    [InlineData("<DVTTe>VND</DVTTe><TGia>1.00<", "<DVTTe>USD</DVTTe><TGia>99999999999999<")]
    [InlineData("<STCKhau>0.000000</STCKhau>", "<STCKhau>0</STCKhau><TSuat>" + Digits25 + "%</TSuat><TThue>9999999999999999</TThue>")]
    [InlineData("</HHDVu>", "</HHDVu><HHDVu><TChat>1</TChat><STT>2</STT><THHDVu>A</THHDVu><ThTien>9999999999999999</ThTien></HHDVu>")]
    public async Task Upload_Should_Return_400_For_Numbers_That_Cannot_Be_Stored(string original, string replacement)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Out Of Range", (SellerTaxCode, SellerName));
        var xml = Encoding.UTF8.GetString(Xml());
        xml.Should().Contain(original);

        var (status, body) = await UploadAsync(tenant, "huge.xml", Encoding.UTF8.GetBytes(xml.Replace(original, replacement)));

        status.Should().Be(HttpStatusCode.BadRequest, body);
        body.Should().Contain("INVOICE_AMOUNT_OUT_OF_RANGE");
        (await CountInvoicesAsync(tenant)).Should().Be(0);
    }

    [IntegrationFact]
    public async Task Upload_Should_Accept_The_Largest_Amount_That_Can_Be_Stored()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Largest Amount", (SellerTaxCode, SellerName));

        var (status, body) = await UploadAsync(tenant, "largest.xml", Xml(9_999_999_999_999_999.99m));

        status.Should().Be(HttpStatusCode.OK, body);
        (await CountInvoicesAsync(tenant)).Should().Be(1);
    }

    [IntegrationFact]
    public async Task Pdf_With_An_Oversized_Total_Should_Not_Fail_And_Manual_Input_Should_Be_Validated()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Oversized Pdf", (SellerTaxCode, SellerName));
        var pdf = InvoicePdfFactory.CreateTextPdf(new[]
        {
            SellerName,
            $"Mã số thuế: {SellerTaxCode}",
            "Ký hiệu: 2C26MOR",
            "Số: 00000622",
            $"Cộng tiền bán hàng hóa, dịch vụ: {Digits25}"
        });

        var (status, body) = await UploadAsync(tenant, "huge.pdf", pdf);

        status.Should().Be(HttpStatusCode.OK, body);
        body.Should().Contain("PDF_TOTAL_AMOUNT_NOT_FOUND");

        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        var invoiceId = await LoadSingleInvoiceIdAsync(tenant);
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/invoices/{invoiceId}/manual-key")
        {
            Content = JsonContent.Create(new ManualKeyRequest(SellerTaxCode, "2", "C26MOR", "00000622", new DateOnly(2026, 11, 25), 1E+20m))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
    }

    private async Task<(HttpStatusCode Status, string Body)> UploadAsync(UploadTestTenant tenant, string name, byte[] data)
    {
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent("INPUT"), "direction");
        multipart.Add(new ByteArrayContent(data), "files", name);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/invoices/upload") { Content = multipart };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<int> CountInvoicesAsync(UploadTestTenant tenant)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Invoices.IgnoreQueryFilters().CountAsync(i => i.CompanyId == tenant.CompanyId);
    }

    private async Task<Guid> LoadSingleInvoiceIdAsync(UploadTestTenant tenant)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Invoices.Where(i => i.CompanyId == tenant.CompanyId).Select(i => i.Id).SingleAsync();
    }

    private static byte[] Xml(decimal totalAmount = 300_000m) =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: SellerTaxCode,
            certCommonName: SellerName,
            serialCode: "C26MOR",
            invoiceNumber: "00000621",
            totalAmount: totalAmount,
            issuer: TestPki.SharedRoot,
            dlhdonId: "OUTOFRANGE621",
            buyerTaxCode: "0105555555").XmlBytes;
}
