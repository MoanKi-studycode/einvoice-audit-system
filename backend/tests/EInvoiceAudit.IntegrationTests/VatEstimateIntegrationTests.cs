using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class VatEstimateIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string Endpoint = "/api/v1/reports/vat-estimate";
    private const string November = "?year=2026&periodType=MONTH&period=11";

    private readonly ApiWebApplicationFactory _factory;

    public VatEstimateIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Estimate_Should_Group_Invoices_And_Move_A_Confirmed_Invoice_Out_Of_Pending()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Vat Estimate");
        await using var other = await UploadTestTenant.CreateAsync(_factory, "Vat Other");
        var token = await tenant.LoginAsync(client);
        await AddAsync(tenant.CompanyId, InvoiceDirection.OUTPUT, 10_000_000m, 1_000_000m);
        await AddAsync(tenant.CompanyId, InvoiceDirection.OUTPUT, 3_000_000m, 300_000m, status: AuditStatus.PENDING_XML);
        await AddAsync(tenant.CompanyId, InvoiceDirection.INPUT, 2_000_000m, 200_000m);
        var pending = await AddAsync(tenant.CompanyId, InvoiceDirection.INPUT, 10_000_000m, 800_000m, paymentMethod: "TM/CK");
        await AddAsync(tenant.CompanyId, InvoiceDirection.INPUT, 1_000_000m, 100_000m, issueDate: new DateOnly(2026, 12, 1));
        await AddAsync(other.CompanyId, InvoiceDirection.INPUT, 2_000_000m, 200_000m);

        var before = await GetAsync(client, token, November + "&group=PENDING");

        before.GetProperty("fromDate").GetString().Should().Be("2026-11-01");
        before.GetProperty("toDate").GetString().Should().Be("2026-11-30");
        before.GetProperty("applicable").GetBoolean().Should().BeTrue();
        before.GetProperty("vatMethodConfigured").GetBoolean().Should().BeFalse();
        before.GetProperty("outputVatVnd").GetDecimal().Should().Be(1_000_000m);
        before.GetProperty("eligibleVatVnd").GetDecimal().Should().Be(200_000m);
        before.GetProperty("confirmedVatVnd").GetDecimal().Should().Be(0m);
        before.GetProperty("pendingVatVnd").GetDecimal().Should().Be(800_000m);
        before.GetProperty("payableVnd").GetDecimal().Should().Be(800_000m);
        before.GetProperty("scenarioPayableVnd").GetDecimal().Should().Be(0m);
        GroupCount(before, "UNEVALUATED").Should().Be(1);
        before.GetProperty("disclaimer").GetString().Should().Contain("không thay thế tờ khai");
        before.GetProperty("dashboardNote").GetString().Should().Contain("Dashboard");
        before.GetProperty("legalBases").GetArrayLength().Should().BeGreaterThan(0);
        before.GetProperty("totalCount").GetInt32().Should().Be(1);
        before.GetProperty("items")[0].GetProperty("id").GetGuid().Should().Be(pending);
        before.GetProperty("items")[0].GetProperty("reason").GetString().Should().Be("SINGLE_OVER_THRESHOLD");
        (await RadarCashlessIdsAsync(client, token)).Should().Contain(pending);

        using (var confirm = await SendAsync(client, token, HttpMethod.Put, "/api/v1/invoices/payment-confirmations",
                   new { invoiceIds = new[] { pending }, status = "CONFIRMED_NON_CASH", reference = "UNC-77", paymentDate = "2026-11-20" }))
        {
            confirm.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var after = await GetAsync(client, token, November + "&vatCarriedForwardVnd=50000");
        after.GetProperty("pendingVatVnd").GetDecimal().Should().Be(0m);
        after.GetProperty("confirmedVatVnd").GetDecimal().Should().Be(800_000m);
        after.GetProperty("differenceVnd").GetDecimal().Should().Be(-50_000m);
        after.GetProperty("payableVnd").GetDecimal().Should().Be(0m);
        after.GetProperty("creditCarriedForwardVnd").GetDecimal().Should().Be(50_000m);
        (await RadarCashlessIdsAsync(client, token)).Should().NotContain(pending);
    }

    [IntegrationFact]
    public async Task Owner_Should_See_Masked_Partners_And_Direct_Companies_Should_Get_No_Deduction()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Vat Owner");
        var (_, ownerEmail) = await tenant.AddUserAsync(UserRole.OWNER);
        var ownerToken = await UploadTestTenant.LoginAsync(client, ownerEmail);
        await AddAsync(tenant.CompanyId, InvoiceDirection.INPUT, 9_000_000m, 900_000m, sellerTaxCode: "001203004005");

        var ownerView = await GetAsync(client, ownerToken, November + "&group=PENDING");
        var row = ownerView.GetProperty("items")[0];
        row.GetProperty("partnerTaxCode").GetString().Should().Be("001******005");
        ownerView.GetRawText().Should().NotContain("001203004005");

        await SetVatMethodAsync(tenant.CompanyId, VatMethod.DIRECT);
        var direct = await GetAsync(client, ownerToken, November);
        direct.GetProperty("applicable").GetBoolean().Should().BeFalse();
        direct.GetProperty("vatMethod").GetString().Should().Be("DIRECT");
        direct.GetProperty("differenceVnd").ValueKind.Should().Be(JsonValueKind.Null);
        direct.GetProperty("deductibleVatVnd").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [IntegrationTheory]
    [InlineData("?year=2026&periodType=MONTH")]
    [InlineData("?year=2026&periodType=MONTH&period=13")]
    [InlineData("?year=2026&periodType=QUARTER&period=5")]
    [InlineData("?year=2026&periodType=YEAR&period=1")]
    [InlineData("?year=1999&periodType=YEAR")]
    [InlineData("?year=2026&periodType=YEAR&vatCarriedForwardVnd=-1")]
    [InlineData("?year=2026&periodType=YEAR&pageSize=101")]
    public async Task Invalid_Parameters_Should_Return_400(string query)
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Vat Invalid");
        var token = await tenant.LoginAsync(client);

        using var response = await SendAsync(client, token, HttpMethod.Get, Endpoint + query, null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
    }

    private static int GroupCount(JsonElement estimate, string group) =>
        estimate.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("group").GetString() == group).GetProperty("count").GetInt32();

    private static async Task<List<Guid>> RadarCashlessIdsAsync(HttpClient client, string token)
    {
        using var response = await SendAsync(client, token, HttpMethod.Get,
            "/api/v1/reports/tax-risk-radar?fromDate=2026-11-01&toDate=2026-11-30&ruleCode=TAX_CASHLESS_SINGLE&pageSize=100", null);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("items").EnumerateArray()
            .SelectMany(item => item.GetProperty("invoices").EnumerateArray().Select(invoice => invoice.GetProperty("id").GetGuid()))
            .ToList();
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string token, string query)
    {
        using var response = await SendAsync(client, token, HttpMethod.Get, Endpoint + query, null);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string token, HttpMethod method, string url, object? body)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private async Task SetVatMethodAsync(Guid companyId, VatMethod method)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var company = await db.Companies.SingleAsync(c => c.Id == companyId);
        company.SettingsJson = (CompanySettings.Parse(company.SettingsJson) with { VatMethod = method }).ToJson();
        await db.SaveChangesAsync();
    }

    private async Task<Guid> AddAsync(
        Guid companyId,
        InvoiceDirection direction,
        decimal beforeTax,
        decimal vat,
        AuditStatus status = AuditStatus.VERIFIED,
        DateOnly? issueDate = null,
        string sellerTaxCode = "0109999991",
        string paymentMethod = "CK")
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var invoice = new Invoice
        {
            CompanyId = companyId,
            Direction = direction,
            TemplateCode = "1",
            SerialCode = "C26TVE",
            InvoiceNumber = Random.Shared.Next(1, 99_999_999).ToString("D8"),
            IssueDate = issueDate ?? new DateOnly(2026, 11, 15),
            SellerTaxCode = sellerTaxCode,
            SellerName = "Nhà cung cấp hư cấu",
            BuyerTaxCode = "0105555555",
            BuyerName = "Khách hàng hư cấu",
            CurrencyCode = "VND",
            TotalBeforeTax = beforeTax,
            TotalVat = vat,
            TotalAmount = beforeTax + vat,
            PaymentMethod = paymentMethod,
            AuditStatus = status
        };
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync();
        return invoice.Id;
    }
}
