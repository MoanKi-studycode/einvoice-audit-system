using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Excel;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class ForeignCurrencyIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string TestPassword = "TestPass@123";
    private const string CompanyTaxCode = "0312345678";
    private const string Period = "fromDate=2026-10-01&toDate=2026-10-31";

    private readonly ApiWebApplicationFactory _factory;

    public ForeignCurrencyIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task List_Report_And_Excel_Should_Sum_The_Same_Vnd_Totals_When_Foreign_Currency_Invoices_Exist()
    {
        using var client = _factory.CreateClient();
        var tenant = await CreateTenantAsync();

        try
        {
            await SeedInvoicesAsync(tenant.CompanyId,
                BuildInvoice(tenant.CompanyId, "00000001", "VND", 1m, 9_090_909m, 909_091m, AuditStatus.VERIFIED),
                BuildInvoice(tenant.CompanyId, "00000002", "USD", 25_400m, 1_000m, 100m, AuditStatus.VERIFIED),
                BuildInvoice(tenant.CompanyId, "00000003", "EUR", null, 500m, 0m, AuditStatus.WARNING),
                BuildInvoice(tenant.CompanyId, "00000004", "VND", 1m, 400_000m, 0m, AuditStatus.VERIFIED, LifecycleStatus.CANCELLED));

            var token = await LoginAsync(client, tenant.Email);

            var list = await GetJsonAsync<InvoiceListResponse>(client, token, $"/api/v1/invoices?direction=INPUT&{Period}&pageSize=50");
            var report = await GetJsonAsync<ReportSummaryResponse>(client, token, $"/api/v1/reports/summary?direction=INPUT&{Period}");

            const decimal expectedVndTotal = 10_000_000m + 27_940_000m;
            list.TotalAmountSum.Should().Be(expectedVndTotal);
            list.UnconvertedInvoiceCount.Should().Be(1);
            report.TotalAmount.Should().Be(expectedVndTotal);
            report.TotalVat.Should().Be(909_091m + 2_540_000m);
            report.UnconvertedInvoiceCount.Should().Be(1);

            var usdRow = list.Items.Single(i => i.InvoiceNumber == "00000002");
            usdRow.CurrencyCode.Should().Be("USD");
            usdRow.ExchangeRate.Should().Be(25_400m);
            usdRow.TotalAmount.Should().Be(1_100m);
            usdRow.TotalAmountVnd.Should().Be(27_940_000m);
            var eurRow = list.Items.Single(i => i.InvoiceNumber == "00000003");
            eurRow.ExchangeRate.Should().BeNull();
            eurRow.TotalAmountVnd.Should().BeNull();

            var excelRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/reports/export-excel?direction=INPUT&{Period}&onlyVerified=false");
            excelRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var excelResponse = await client.SendAsync(excelRequest);
            excelResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            using var workbookStream = new MemoryStream(await excelResponse.Content.ReadAsByteArrayAsync());
            using var workbook = new XLWorkbook(workbookStream);
            var sheet = workbook.Worksheet("BangKeHoaDon");
            var totalRow = sheet.RowsUsed().Single(r => r.Cell(1).GetString() == "TỔNG CỘNG (VND)");
            totalRow.Cell(ClosedXmlReportService.LastVndColumn).GetValue<decimal>().Should().Be(expectedVndTotal);
            totalRow.Cell(ClosedXmlReportService.LastVndColumn).GetValue<decimal>().Should().Be(list.TotalAmountSum);

            var usdExcelRow = sheet.RowsUsed().Single(r => r.Cell(5).GetString() == "00000002");
            usdExcelRow.Cell(ClosedXmlReportService.CurrencyColumn).GetString().Should().Be("USD");
            usdExcelRow.Cell(ClosedXmlReportService.ExchangeRateColumn).GetValue<decimal>().Should().Be(25_400m);
            usdExcelRow.Cell(ClosedXmlReportService.OriginalAmountColumn).GetValue<decimal>().Should().Be(1_100m);
            var eurExcelRow = sheet.RowsUsed().Single(r => r.Cell(5).GetString() == "00000003");
            eurExcelRow.Cell(ClosedXmlReportService.FirstVndColumn).GetString().Should().Be(ClosedXmlReportService.MissingRateLabel);
        }
        finally
        {
            await PurgeTenantAsync(tenant);
        }
    }

    [IntegrationFact]
    public async Task Uploaded_Usd_Xml_Should_Store_Original_Amount_Rate_And_Converted_Vnd_Totals()
    {
        using var client = _factory.CreateClient();
        var tenant = await CreateTenantAsync();

        try
        {
            var token = await LoginAsync(client, tenant.Email);

            var usdInvoiceId = await UploadXmlAsync(client, token, "usd.xml", BuildUnsignedXml("00000011", "USD", "<TGia>25400</TGia>"));
            var usdDetail = await GetJsonAsync<InvoiceDetailDto>(client, token, $"/api/v1/invoices/{usdInvoiceId}");

            usdDetail.CurrencyCode.Should().Be("USD");
            usdDetail.ExchangeRate.Should().Be(25_400m);
            usdDetail.TotalAmount.Should().Be(1_100m);
            usdDetail.TotalBeforeTaxVnd.Should().Be(25_400_000m);
            usdDetail.TotalVatVnd.Should().Be(2_540_000m);
            usdDetail.TotalAmountVnd.Should().Be(27_940_000m);
            var usdMath = usdDetail.AuditChecks.Single(c => c.CheckCode == "MATH");
            usdMath.Status.Should().Be("PASS");
            ReadDetail(usdMath.DetailsJson, "vatRateSummary").Should().Be("MATCHED");

            var missingRateInvoiceId = await UploadXmlAsync(client, token, "usd-no-rate.xml", BuildUnsignedXml("00000012", "USD", string.Empty));
            var missingRateDetail = await GetJsonAsync<InvoiceDetailDto>(client, token, $"/api/v1/invoices/{missingRateInvoiceId}");

            missingRateDetail.ExchangeRate.Should().BeNull();
            missingRateDetail.TotalAmountVnd.Should().BeNull();
            var missingRateMath = missingRateDetail.AuditChecks.Single(c => c.CheckCode == "MATH");
            missingRateMath.Status.Should().Be("WARNING");
            ReadDetail(missingRateMath.DetailsJson, "errorCode").Should().Be("EXCHANGE_RATE_MISSING");

            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == usdInvoiceId);
            stored.TotalAmountVnd.Should().Be(27_940_000m);
        }
        finally
        {
            await PurgeTenantAsync(tenant);
        }
    }

    private static string? ReadDetail(string? detailsJson, string key)
    {
        using var document = JsonDocument.Parse(detailsJson ?? "{}");
        return document.RootElement.TryGetProperty(key, out var value) ? value.GetString() : null;
    }

    private static Invoice BuildInvoice(
        Guid companyId,
        string invoiceNumber,
        string currencyCode,
        decimal? exchangeRate,
        decimal totalBeforeTax,
        decimal totalVat,
        AuditStatus auditStatus,
        LifecycleStatus lifecycleStatus = LifecycleStatus.ORIGINAL) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        Direction = InvoiceDirection.INPUT,
        TemplateCode = "1",
        SerialCode = "C26TFX",
        InvoiceNumber = invoiceNumber,
        IssueDate = new DateOnly(2026, 10, 15),
        SellerTaxCode = "0100109106",
        SellerName = "Foreign Currency Seller",
        BuyerTaxCode = CompanyTaxCode,
        CurrencyCode = currencyCode,
        ExchangeRate = exchangeRate,
        TotalBeforeTax = totalBeforeTax,
        TotalVat = totalVat,
        TotalAmount = totalBeforeTax + totalVat,
        LifecycleStatus = lifecycleStatus,
        AuditStatus = auditStatus
    };

    private async Task SeedInvoicesAsync(Guid companyId, params Invoice[] invoices)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Invoices.AddRange(invoices);
        await db.SaveChangesAsync();
    }

    private static async Task<Guid> UploadXmlAsync(HttpClient client, string token, string fileName, string xml)
    {
        var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent("INPUT"), "direction");
        var part = new ByteArrayContent(Encoding.UTF8.GetBytes(xml));
        part.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        multipart.Add(part, "files", fileName);

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/invoices/upload") { Content = multipart };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var batch = await response.Content.ReadFromJsonAsync<BatchUploadResponse>();
        batch!.Processed.Should().ContainSingle();
        return batch.Processed[0].InvoiceId;
    }

    private static async Task<T> GetJsonAsync<T>(HttpClient client, string token, string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<TestTenant> CreateTenantAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var company = new Company { Id = Guid.NewGuid(), Name = "Foreign Currency Probe", TaxCode = CompanyTaxCode };
        var user = new User
        {
            Id = Guid.NewGuid(),
            CompanyId = company.Id,
            Email = $"fx-{Guid.NewGuid():N}@local.test",
            PasswordHash = hasher.Hash(TestPassword),
            FullName = "Foreign Currency Admin",
            Role = UserRole.ADMIN,
            IsActive = true
        };
        db.Companies.Add(company);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return new TestTenant(company.Id, user.Id, user.Email);
    }

    private async Task PurgeTenantAsync(TestTenant tenant)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var invoiceIds = await db.Invoices.IgnoreQueryFilters().Where(i => i.CompanyId == tenant.CompanyId).Select(i => i.Id).ToListAsync();
        foreach (var invoiceId in invoiceIds)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_checks WHERE invoice_id = {invoiceId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoice_items WHERE invoice_id = {invoiceId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoice_files WHERE invoice_id = {invoiceId}");
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoices WHERE company_id = {tenant.CompanyId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_logs WHERE company_id = {tenant.CompanyId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM revoked_refresh_tokens WHERE user_id = {tenant.UserId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE id = {tenant.UserId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM companies WHERE id = {tenant.CompanyId}");
    }

    private static async Task<string> LoginAsync(HttpClient client, string email)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, TestPassword));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken;
    }

    private static string BuildUnsignedXml(string invoiceNumber, string currency, string rateElement) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <HDon>
          <DLHDon Id="FX-{invoiceNumber}">
            <TTChung>
              <PBan>2.1.0</PBan>
              <THDon>Hóa đơn giá trị gia tăng</THDon>
              <KHMSHDon>1</KHMSHDon>
              <KHHDon>C26TFX</KHHDon>
              <SHDon>{invoiceNumber}</SHDon>
              <NLap>2026-10-20</NLap>
              <DVTTe>{currency}</DVTTe>
              {rateElement}
            </TTChung>
            <NDHDon>
              <NBan><Ten>FOREIGN SELLER</Ten><MST>0100109106</MST></NBan>
              <NMua><Ten>FOREIGN CURRENCY PROBE</Ten><MST>{CompanyTaxCode}</MST></NMua>
              <DSHHDVu>
                <HHDVu><TChat>1</TChat><STT>1</STT><THHDVu>Dịch vụ tư vấn</THHDVu><SLuong>2</SLuong><DGia>500</DGia><ThTien>1000</ThTien><TSuat>10%</TSuat><TThue>100</TThue></HHDVu>
              </DSHHDVu>
              <TToan>
                <THTTLTSuat><LTSuat><TSuat>10%</TSuat><ThTien>1000</ThTien><TThue>100</TThue></LTSuat></THTTLTSuat>
                <TgTCThue>1000</TgTCThue><TgTThue>100</TgTThue><TTCKTMai>0</TTCKTMai><TgTTTBSo>1100</TgTTTBSo>
              </TToan>
            </NDHDon>
          </DLHDon>
        </HDon>
        """;

    private sealed record TestTenant(Guid CompanyId, Guid UserId, string Email);
}
