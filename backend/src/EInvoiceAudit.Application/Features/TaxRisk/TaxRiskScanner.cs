using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.TaxRisk;

public sealed class TaxRiskScanner : ITaxRiskScanner
{
    private readonly IAppDbContext _dbContext;

    public TaxRiskScanner(IAppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<TaxRiskScanResult> ScanAsync(
        TaxRiskScanRequest request,
        CancellationToken cancellationToken = default)
    {
        var period = InvoicesInScope(request);
        var counted = await ResolveSigningTimesAsync(
            await Project(period.WhereCountedInTotals()).ToListAsync(cancellationToken),
            cancellationToken);
        var cancelled = await LoadCancelledAsync(request, period, cancellationToken);

        var findings = TaxRiskRules.FindCashlessRisks(counted, request.Settings.Risk)
            .Concat(TaxRiskRules.FindSameDaySplits(counted, request.Settings.Risk))
            .Concat(TaxRiskRules.FindLateSignings(counted, request.Settings.Risk))
            .Concat(TaxRiskRules.FindCancelled(cancelled))
            .ToList();

        return new TaxRiskScanResult(findings, CollectUnevaluated(counted));
    }

    private IQueryable<Invoice> InvoicesInScope(TaxRiskScanRequest request)
    {
        var query = _dbContext.Invoices
            .AsNoTracking()
            .Where(invoice => invoice.CompanyId == request.CompanyId &&
                              !invoice.Deleted &&
                              invoice.IssueDate >= request.FromDate &&
                              invoice.IssueDate <= request.ToDate);

        return request.Direction is { } direction
            ? query.Where(invoice => invoice.Direction == direction)
            : query;
    }

    private async Task<IReadOnlyList<RiskInvoice>> LoadCancelledAsync(
        TaxRiskScanRequest request,
        IQueryable<Invoice> period,
        CancellationToken cancellationToken)
    {
        var cancelledByGdt = await GdtCancellationReader.LoadCancelledInvoiceIdsAsync(_dbContext, request, cancellationToken);
        var invoices = await Project(period.Where(invoice =>
                invoice.LifecycleStatus == LifecycleStatus.CANCELLED || cancelledByGdt.Contains(invoice.Id)))
            .ToListAsync(cancellationToken);

        return invoices
            .Select(invoice => invoice with
            {
                CancelledSource = cancelledByGdt.Contains(invoice.Id) ? CancelledSource.GDT_RECONCILIATION : CancelledSource.SYSTEM
            })
            .ToList();
    }

    private async Task<IReadOnlyList<RiskInvoice>> ResolveSigningTimesAsync(
        List<RiskInvoice> invoices,
        CancellationToken cancellationToken)
    {
        var missing = invoices.Where(invoice => invoice.SigningTime is null).Select(invoice => invoice.Id).ToArray();
        var recovered = await TrustedSigningTime.LoadFromAuditChecksAsync(_dbContext, missing, cancellationToken);

        return recovered.Count == 0
            ? invoices
            : invoices
                .Select(invoice => recovered.TryGetValue(invoice.Id, out var signingTime)
                    ? invoice with { SigningTime = signingTime }
                    : invoice)
                .ToList();
    }

    private static IReadOnlyList<UnevaluatedInvoices> CollectUnevaluated(IReadOnlyList<RiskInvoice> invoices) =>
        new[]
            {
                new UnevaluatedInvoices(
                    UnevaluatedReason.AMOUNT_NOT_CONVERTED,
                    invoices.Where(invoice => TaxRiskRules.IsCashlessScope(invoice) && invoice.TotalAmountVnd is null)
                        .Select(invoice => invoice.Id).ToList()),
                new UnevaluatedInvoices(
                    UnevaluatedReason.SIGNING_TIME_UNAVAILABLE,
                    invoices.Where(invoice => TaxRiskRules.IsSigningDeadlineScope(invoice) && invoice.SigningTime is null)
                        .Select(invoice => invoice.Id).ToList())
            }
            .Where(group => group.InvoiceIds.Count > 0)
            .ToList();

    private static IQueryable<RiskInvoice> Project(IQueryable<Invoice> invoices) =>
        invoices
            .OrderBy(invoice => invoice.IssueDate)
            .ThenBy(invoice => invoice.InvoiceNumber)
            .ThenBy(invoice => invoice.Id)
            .Select(invoice => new RiskInvoice(
                invoice.Id,
                invoice.Direction,
                invoice.TemplateCode,
                invoice.SerialCode,
                invoice.InvoiceNumber,
                invoice.IssueDate,
                invoice.SigningTime,
                invoice.PaymentMethod,
                invoice.SellerTaxCode,
                invoice.SellerName,
                invoice.TotalAmountVnd,
                invoice.LifecycleStatus,
                invoice.AuditStatus));
}
