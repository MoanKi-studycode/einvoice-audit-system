using System.Text.Json;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Reconciliation;
using EInvoiceAudit.Application.Features.TaxRisk;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class TaxRiskScannerIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private static readonly DateOnly From = new(2025, 1, 1);
    private static readonly DateOnly To = new(2026, 12, 31);
    private static readonly DateOnly Day = new(2026, 3, 4);

    private readonly ApiWebApplicationFactory _factory;

    public TaxRiskScannerIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Scan_Should_Apply_Exclusions_Per_Rule_And_Leave_Audit_Data_Untouched()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Risk Scan");
        await using var other = await UploadTestTenant.CreateAsync(_factory, "Risk Scan Other");
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var cash = Add(db, tenant, "1", 8_000_000, "TM");
        Add(db, tenant, "2", 8_000_000, "TM", audit: AuditStatus.INVALID);
        Add(db, tenant, "3", 8_000_000, "TM", lifecycle: LifecycleStatus.REPLACED);
        Add(db, tenant, "4", 8_000_000, "TM", deleted: true);
        var foreign = Add(db, tenant, "5", 900, "TM", currency: "USD");
        var cancelled = Add(db, tenant, "6", 8_000_000, "TM", lifecycle: LifecycleStatus.CANCELLED);
        Add(db, other, "7", 8_000_000, "TM");
        var late = Add(db, tenant, "8", 1_000_000, "CK", signed: new DateTimeOffset(2026, 3, 10, 2, 0, 0, TimeSpan.Zero));
        await db.SaveChangesAsync();
        var before = await SnapshotAsync(db, tenant.CompanyId);

        var result = await ScanAsync(tenant.CompanyId);

        Ids(result, RiskRule.TAX_CASHLESS_SINGLE).Should().Equal(cash);
        Ids(result, RiskRule.TAX_LATE_SIGNING).Should().Equal(late);
        Ids(result, RiskRule.TAX_POST_2025_CANCELLED).Should().Equal(cancelled);
        result.Unevaluated.Should().ContainSingle(u => u.Reason == UnevaluatedReason.AMOUNT_NOT_CONVERTED)
            .Which.InvoiceIds.Should().Equal(foreign);
        result.Unevaluated.Should().ContainSingle(u => u.Reason == UnevaluatedReason.SIGNING_TIME_UNAVAILABLE)
            .Which.InvoiceIds.Should().BeEquivalentTo(new[] { cash, foreign });
        (await SnapshotAsync(db, tenant.CompanyId)).Should().Equal(before);
    }

    [IntegrationFact]
    public async Task Scan_Should_Read_Signing_Time_From_Audit_Details_When_The_Column_Is_Empty()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Risk Signing");
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = Add(db, tenant, "1", 1_000_000, "CK");
        db.AuditChecks.Add(new AuditCheck
        {
            InvoiceId = id,
            CheckCode = AuditCheckCode.SIGNING_TIME,
            Status = AuditCheckStatus.WARNING,
            Message = "x",
            DetailsJson = """{"signingTimeUtc":"2026-03-20T02:00:00.0000000+00:00","signingTimeCoverage":"Signed"}""",
            CheckedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();

        var result = await ScanAsync(tenant.CompanyId);

        Ids(result, RiskRule.TAX_LATE_SIGNING).Should().Equal(id);
        result.Unevaluated.Should().BeEmpty();
    }

    [IntegrationFact]
    public async Task Cancellation_Should_Come_From_The_Latest_Reconciliation_That_Found_The_Invoice()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Risk Cancel");
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stillCancelled = Add(db, tenant, "1", 1_000_000, "CK");
        var laterMatched = Add(db, tenant, "2", 1_000_000, "CK");
        var onlyInDeletedSession = Add(db, tenant, "3", 1_000_000, "CK");
        await db.SaveChangesAsync();

        await AddSessionAsync(db, tenant, deleted: false, matched: Array.Empty<Guid>(), mismatched: new[]
        {
            (stillCancelled, ReconciliationService.StatusMismatchGdtCancelledCode),
            (laterMatched, ReconciliationService.StatusMismatchGdtCancelledCode)
        });
        await AddSessionAsync(db, tenant, deleted: false, matched: new[] { laterMatched }, mismatched: new[] { (stillCancelled, "MISSING_IN_GDT") });
        await AddSessionAsync(db, tenant, deleted: true, matched: Array.Empty<Guid>(), mismatched: new[]
        {
            (onlyInDeletedSession, ReconciliationService.StatusMismatchGdtCancelledCode)
        });

        var result = await ScanAsync(tenant.CompanyId);

        Ids(result, RiskRule.TAX_POST_2025_CANCELLED).Should().Equal(stillCancelled);
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM reconciliation_sessions WHERE company_id = {tenant.CompanyId}");
    }

    [IntegrationFact]
    public async Task Scan_Should_Honour_Period_And_Direction()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Risk Period");
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Add(db, tenant, "1", 8_000_000, "TM");
        await db.SaveChangesAsync();

        (await ScanAsync(tenant.CompanyId, from: Day.AddDays(1))).Findings.Should().BeEmpty();
        (await ScanAsync(tenant.CompanyId, direction: InvoiceDirection.OUTPUT)).Findings.Should().BeEmpty();
        (await ScanAsync(tenant.CompanyId, from: Day)).Findings.Should().ContainSingle();
    }

    private async Task<TaxRiskScanResult> ScanAsync(Guid companyId, DateOnly? from = null, InvoiceDirection? direction = null)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ITaxRiskScanner>()
            .ScanAsync(new TaxRiskScanRequest(companyId, new CompanySettings(), from ?? From, To, direction), CancellationToken.None);
    }

    private static IEnumerable<Guid> Ids(TaxRiskScanResult result, RiskRule rule) =>
        result.Findings.Where(f => f.Rule == rule).SelectMany(f => f.Invoices).Select(i => i.Id);

    private static Guid Add(
        AppDbContext db,
        UploadTestTenant tenant,
        string number,
        decimal amount,
        string? method,
        AuditStatus audit = AuditStatus.WARNING,
        LifecycleStatus lifecycle = LifecycleStatus.ORIGINAL,
        bool deleted = false,
        string currency = "VND",
        DateTimeOffset? signed = null)
    {
        var invoice = new Invoice
        {
            CompanyId = tenant.CompanyId,
            Direction = InvoiceDirection.INPUT,
            TemplateCode = "1",
            SerialCode = "C26TRS",
            InvoiceNumber = number,
            IssueDate = Day,
            SigningTime = signed,
            PaymentMethod = method,
            SellerTaxCode = "0100000002",
            SellerName = "Người bán giả lập",
            CurrencyCode = currency,
            ExchangeRate = currency == "VND" ? 1m : null,
            TotalAmount = amount,
            AuditStatus = audit,
            LifecycleStatus = lifecycle
        };
        invoice.RecalculateVndTotals();
        if (deleted)
        {
            invoice.MarkDeleted();
        }

        db.Invoices.Add(invoice);
        return invoice.Id;
    }

    private static async Task AddSessionAsync(
        AppDbContext db,
        UploadTestTenant tenant,
        bool deleted,
        Guid[] matched,
        (Guid Id, string Reason)[] mismatched)
    {
        var details = new
        {
            matched = matched.Select(id => new { internalInvoiceId = id }),
            missingInInternal = Array.Empty<ReconciliationMissingInternalItemDto>(),
            missingOrMismatchInGdt = mismatched.Select(m => new { internalInvoiceId = m.Id, reasonCode = m.Reason })
        };
        var session = new ReconciliationSession
        {
            CompanyId = tenant.CompanyId,
            SourceFormat = ReconciliationSourceFormat.GDT_EXCEL,
            Direction = InvoiceDirection.INPUT,
            PeriodFrom = new DateOnly(2026, 3, 1),
            PeriodTo = new DateOnly(2026, 3, 31),
            DetailsJson = JsonSerializer.Serialize(details),
            CreatedBy = tenant.UserId
        };
        if (deleted)
        {
            session.MarkDeleted();
        }

        db.ReconciliationSessions.Add(session);
        await db.SaveChangesAsync();
    }

    private static Task<List<string>> SnapshotAsync(AppDbContext db, Guid companyId) =>
        db.Database.SqlQuery<string>($"""
            SELECT to_jsonb(i)::text AS "Value" FROM invoices i WHERE company_id = {companyId}
            UNION ALL SELECT to_jsonb(a)::text FROM audit_checks a JOIN invoices i ON i.id = a.invoice_id WHERE i.company_id = {companyId}
            ORDER BY 1
            """).ToListAsync();
}
