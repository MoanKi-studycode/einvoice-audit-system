using System.Net.Http.Headers;
using System.Net.Http.Json;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.TaxRisk;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class AnomalyScannerIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private static readonly DateOnly From = new(2026, 3, 1);
    private static readonly DateOnly To = new(2026, 3, 31);

    private readonly ApiWebApplicationFactory _factory;

    public AnomalyScannerIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Price_History_Should_Skip_Excluded_Invoices_And_Match_The_Dashboard()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Anomaly Price");
        await using var other = await UploadTestTenant.CreateAsync(_factory, "Anomaly Price Other");
        var current = Build(tenant, 50, new DateOnly(2026, 3, 4), price: 200m);
        await SaveAsync(
            Build(tenant, 1, new DateOnly(2026, 1, 1), price: 100m),
            Build(tenant, 2, new DateOnly(2026, 1, 2), price: 100m),
            Build(tenant, 3, new DateOnly(2026, 1, 3), price: 4m, currency: "USD", rate: 25m),
            Build(tenant, 4, new DateOnly(2026, 1, 4), price: 900m, audit: AuditStatus.INVALID),
            Build(tenant, 5, new DateOnly(2026, 1, 5), price: 900m, lifecycle: LifecycleStatus.REPLACED),
            Build(tenant, 6, new DateOnly(2026, 1, 6), price: 900m, lifecycle: LifecycleStatus.CANCELLED),
            Build(tenant, 7, new DateOnly(2026, 1, 7), price: 900m, deleted: true),
            Build(tenant, 8, new DateOnly(2026, 1, 8), price: 900m, currency: "USD", rate: null),
            Build(tenant, 9, new DateOnly(2026, 1, 9), price: 900m, related: """{"kind":"ADJUSTMENT","serialCode":"C26TAN","invoiceNumber":"1"}"""),
            Build(other, 10, new DateOnly(2026, 1, 10), price: 900m),
            current);

        var finding = (await ScanAsync(tenant)).Findings.Single(f => f.Rule == RiskRule.ANOMALY_PRICE_SPIKE);

        finding.Invoices.Should().ContainSingle().Which.Id.Should().Be(current.Id);
        finding.Metrics["medianPriceVnd"].Should().Be("100");
        finding.Metrics["priorInvoiceCount"].Should().Be("3");

        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await tenant.LoginAsync(client));
        var summary = await client.GetFromJsonAsync<ReportSummaryResponse>("/api/v1/reports/summary?fromDate=2026-03-01&toDate=2026-03-31");
        var anomaly = summary!.PriceAnomalies.Should().ContainSingle().Subject;
        anomaly.InvoiceId.Should().Be(current.Id);
        anomaly.BaselineMedianPrice.Should().Be(100m);
        anomaly.SpikePercent.ToString("0.##").Should().Be(finding.Metrics["changePercent"]);
    }

    [IntegrationFact]
    public async Task Correction_Ratio_Should_Keep_Replaced_But_Drop_Invalid_And_Deleted()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Anomaly Vendor");
        var day = new DateOnly(2026, 3, 4);
        await SaveAsync(
            Build(tenant, 1, day, lifecycle: LifecycleStatus.REPLACED),
            Build(tenant, 2, day, lifecycle: LifecycleStatus.REPLACED),
            Build(tenant, 3, day),
            Build(tenant, 4, day),
            Build(tenant, 5, day, audit: AuditStatus.INVALID),
            Build(tenant, 6, day, deleted: true));

        Vendor(await ScanAsync(tenant)).Should().BeEmpty();

        await SaveAsync(Build(tenant, 7, day));

        Vendor(await ScanAsync(tenant)).Should().ContainSingle().Which.Metrics["ratioPct"].Should().Be("40");
    }

    [IntegrationFact]
    public async Task Number_Gaps_Should_Cover_The_Whole_Year_And_Include_Input_Only_When_Asked()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Anomaly Gap");
        await SaveAsync(
            Build(tenant, 1, new DateOnly(2026, 1, 5), InvoiceDirection.OUTPUT),
            Build(tenant, 2, new DateOnly(2026, 2, 5), InvoiceDirection.OUTPUT, lifecycle: LifecycleStatus.REPLACED),
            Build(tenant, 3, new DateOnly(2026, 2, 6), InvoiceDirection.OUTPUT, deleted: true),
            Build(tenant, 6, new DateOnly(2026, 3, 4), InvoiceDirection.OUTPUT),
            Build(tenant, 40, new DateOnly(2025, 12, 31), InvoiceDirection.OUTPUT),
            Build(tenant, 1, new DateOnly(2026, 3, 4)),
            Build(tenant, 9, new DateOnly(2026, 3, 4)));

        var gaps = Gaps(await ScanAsync(tenant));
        gaps.Select(f => f.Metrics["numberState"]).Should().Equal("MISSING", "SOFT_DELETED");
        gaps[0].NumberRanges.Should().Equal(new NumberRange(4, 5));
        gaps[1].NumberRanges.Should().Equal(new NumberRange(3, 3));

        Gaps(await ScanAsync(tenant, InvoiceDirection.INPUT)).Should().BeEmpty();
        Gaps(await ScanAsync(tenant, InvoiceDirection.INPUT, includeInputGaps: true)).Should().ContainSingle()
            .Which.NumberRanges.Should().Equal(new NumberRange(2, 8));
    }

    private static IReadOnlyList<RiskFinding> Vendor(TaxRiskScanResult result) =>
        result.Findings.Where(f => f.Rule == RiskRule.ANOMALY_VENDOR_BEHAVIOR).ToList();

    private static IReadOnlyList<RiskFinding> Gaps(TaxRiskScanResult result) =>
        result.Findings.Where(f => f.Rule == RiskRule.ANOMALY_NUMBER_GAP).ToList();

    private async Task<TaxRiskScanResult> ScanAsync(
        UploadTestTenant tenant,
        InvoiceDirection? direction = null,
        bool includeInputGaps = false)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ITaxRiskScanner>()
            .ScanAsync(new TaxRiskScanRequest(tenant.CompanyId, new CompanySettings(), From, To, direction, includeInputGaps));
    }

    private async Task SaveAsync(params Invoice[] invoices)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var deleted = invoices.Where(invoice => invoice.Deleted).ToList();
        deleted.ForEach(invoice => invoice.Deleted = false);
        db.Invoices.AddRange(invoices);
        await db.SaveChangesAsync();
        deleted.ForEach(invoice => invoice.MarkDeleted());
        await db.SaveChangesAsync();
    }

    private static Invoice Build(
        UploadTestTenant tenant,
        int number,
        DateOnly issueDate,
        InvoiceDirection direction = InvoiceDirection.INPUT,
        decimal price = 100m,
        AuditStatus audit = AuditStatus.VERIFIED,
        LifecycleStatus lifecycle = LifecycleStatus.ORIGINAL,
        bool deleted = false,
        string currency = "VND",
        decimal? rate = 1m,
        string? related = null)
    {
        var invoice = new Invoice
        {
            CompanyId = tenant.CompanyId,
            Direction = direction,
            TemplateCode = "1",
            SerialCode = "C26TAN",
            InvoiceNumber = number.ToString("D8"),
            IssueDate = issueDate,
            PaymentMethod = "CK",
            SellerTaxCode = direction == InvoiceDirection.INPUT ? "0100000002" : "0105555555",
            SellerName = "Người bán giả lập",
            CurrencyCode = currency,
            ExchangeRate = rate,
            TotalAmount = price,
            AuditStatus = audit,
            LifecycleStatus = lifecycle,
            RelatedInvoiceRef = related,
            Items = new List<InvoiceItem>
            {
                new() { LineNo = 1, ItemName = "Mặt hàng mẫu", Unit = "kg", Quantity = 1m, UnitPrice = price, LineTotal = price }
            }
        };
        if (deleted)
        {
            invoice.MarkDeleted();
        }

        return invoice;
    }
}
