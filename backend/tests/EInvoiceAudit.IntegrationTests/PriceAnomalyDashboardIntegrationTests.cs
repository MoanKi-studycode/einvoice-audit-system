using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class PriceAnomalyDashboardIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private readonly ApiWebApplicationFactory _factory;

    public PriceAnomalyDashboardIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Two_Prior_Invoices_Should_Not_Raise_A_Price_Alert()
    {
        var anomalies = await GetAnomaliesAsync("kg", 100_000m, 100_000m);

        anomalies.Should().BeEmpty();
    }

    [IntegrationFact]
    public async Task One_Outlier_In_The_History_Should_Not_Hide_A_Spike()
    {
        var anomalies = await GetAnomaliesAsync("kg", 100_000m, 100_000m, 100_000m, 900_000m);

        anomalies.Should().ContainSingle().Which.SpikePercent.Should().Be(50m);
    }

    [IntegrationFact]
    public async Task Different_Units_Should_Not_Be_Compared()
    {
        var anomalies = await GetAnomaliesAsync("thùng", 100_000m, 100_000m, 100_000m);

        anomalies.Should().BeEmpty();
    }

    [IntegrationFact]
    public async Task Items_Without_A_Stable_Price_Should_Not_Raise_Alerts()
    {
        var anomalies = await GetAnomaliesAsync("kg", 20_000m, 50_000m, 100_000m, 250_000m, 900_000m);

        anomalies.Should().BeEmpty();
    }

    [IntegrationFact]
    public async Task Price_Drops_Should_Be_Reported_With_A_Negative_Change()
    {
        var anomalies = await GetAnomaliesAsync("kg", 300_000m, 300_000m, 300_000m);

        anomalies.Should().ContainSingle().Which.SpikePercent.Should().Be(-50m);
    }

    private async Task<IReadOnlyList<PriceAnomalyDto>> GetAnomaliesAsync(string historyUnit, params decimal[] history)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Price Dashboard");
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            for (var i = 0; i < history.Length; i++)
            {
                db.Invoices.Add(BuildInvoice(tenant.CompanyId, i + 1, new DateOnly(2026, 1, 5 + i), historyUnit, history[i]));
            }

            db.Invoices.Add(BuildInvoice(tenant.CompanyId, 99, new DateOnly(2026, 3, 4), "kg", 150_000m));
            await db.SaveChangesAsync();
        }

        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await tenant.LoginAsync(client));
        using var response = await client.GetAsync("/api/v1/reports/summary?direction=INPUT&fromDate=2026-03-01&toDate=2026-03-31");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<ReportSummaryResponse>())!.PriceAnomalies;
    }

    private static Invoice BuildInvoice(Guid companyId, int number, DateOnly issueDate, string unit, decimal unitPrice) =>
        new()
        {
            CompanyId = companyId,
            Direction = InvoiceDirection.INPUT,
            TemplateCode = "1",
            SerialCode = "C26TPA",
            InvoiceNumber = number.ToString("D8"),
            IssueDate = issueDate,
            SellerTaxCode = "0100000002",
            SellerName = "Người bán giả lập",
            TotalAmount = unitPrice,
            AuditStatus = AuditStatus.VERIFIED,
            Items = new List<InvoiceItem>
            {
                new() { LineNo = 1, ItemName = "Mặt hàng mẫu", Unit = unit, Quantity = 1m, UnitPrice = unitPrice, LineTotal = unitPrice }
            }
        };
}
