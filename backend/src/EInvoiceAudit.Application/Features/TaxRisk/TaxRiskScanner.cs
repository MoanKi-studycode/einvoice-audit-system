using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Application.Features.PriceHistory;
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
        var valid = await ResolveSigningTimesAsync(
            await Project(period.WhereNotInvalid()).ToListAsync(cancellationToken),
            cancellationToken);
        var counted = valid
            .Where(invoice => invoice.LifecycleStatus is not (LifecycleStatus.REPLACED or LifecycleStatus.CANCELLED))
            .ToList();
        var cancelled = await LoadCancelledAsync(request, period, cancellationToken);
        var priceSpikes = await DetectPriceSpikesAsync(request, cancellationToken);
        var numbered = await LoadNumberedAsync(request, cancellationToken);

        var findings = TaxRiskRules.FindCashlessRisks(counted, request.Settings.Risk)
            .Concat(TaxRiskRules.FindSameDaySplits(counted, request.Settings.Risk))
            .Concat(TaxRiskRules.FindLateSignings(counted, request.Settings.Risk))
            .Concat(TaxRiskRules.FindCancelled(cancelled))
            .Concat(AnomalyRules.DescribePriceSpikes(priceSpikes.Spikes, counted.ToDictionary(invoice => invoice.Id), request.Settings.PriceSpikeThresholdPct))
            .Concat(AnomalyRules.FindFrequentCorrections(valid, request.Settings.Risk))
            .Concat(AnomalyRules.FindOffHoursSigning(valid, request.Settings.Risk))
            .Concat(AnomalyRules.FindNumberGaps(numbered))
            .ToList();

        return new TaxRiskScanResult(findings, CollectUnevaluated(counted, priceSpikes.UnstableItemInvoiceIds));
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

    private async Task<PriceSpikeResult> DetectPriceSpikesAsync(
        TaxRiskScanRequest request,
        CancellationToken cancellationToken)
    {
        var points = await PriceHistoryReader.LoadAsync(
            _dbContext,
            request.CompanyId,
            request.Direction,
            request.FromDate,
            request.ToDate,
            cancellationToken);
        return PriceSpikeDetector.Detect(points, request.FromDate, request.Settings.PriceSpikeThresholdPct);
    }

    private async Task<IReadOnlyList<NumberedInvoice>> LoadNumberedAsync(
        TaxRiskScanRequest request,
        CancellationToken cancellationToken)
    {
        var includeOutput = request.Direction != InvoiceDirection.INPUT;
        var includeInput = request.IncludeInputNumberGaps && request.Direction != InvoiceDirection.OUTPUT;
        if (!includeOutput && !includeInput)
        {
            return Array.Empty<NumberedInvoice>();
        }

        var yearStart = new DateOnly(request.FromDate.Year, 1, 1);
        var yearEnd = new DateOnly(request.ToDate.Year, 12, 31);
        var invoices = _dbContext.Invoices
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(invoice => invoice.CompanyId == request.CompanyId &&
                              invoice.IssueDate >= yearStart &&
                              invoice.IssueDate <= yearEnd &&
                              ((includeOutput && invoice.Direction == InvoiceDirection.OUTPUT) ||
                               (includeInput && invoice.Direction == InvoiceDirection.INPUT)));

        var active = await Project(invoices.Where(invoice => !invoice.Deleted)).ToListAsync(cancellationToken);
        var deleted = await Project(invoices.Where(invoice => invoice.Deleted)).ToListAsync(cancellationToken);
        return active.Select(invoice => new NumberedInvoice(invoice, Deleted: false))
            .Concat(deleted.Select(invoice => new NumberedInvoice(invoice, Deleted: true)))
            .ToList();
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

    private static IReadOnlyList<UnevaluatedInvoices> CollectUnevaluated(
        IReadOnlyList<RiskInvoice> invoices,
        IReadOnlyCollection<Guid> unstablePriceInvoiceIds) =>
        new[]
            {
                new UnevaluatedInvoices(
                    UnevaluatedReason.AMOUNT_NOT_CONVERTED,
                    invoices.Where(invoice => invoice.TotalAmountVnd is null)
                        .Select(invoice => invoice.Id).ToList()),
                new UnevaluatedInvoices(
                    UnevaluatedReason.SIGNING_TIME_UNAVAILABLE,
                    invoices.Where(invoice => TaxRiskRules.IsSigningDeadlineScope(invoice) && invoice.SigningTime is null)
                        .Select(invoice => invoice.Id).ToList()),
                new UnevaluatedInvoices(UnevaluatedReason.PRICE_NOT_STABLE, unstablePriceInvoiceIds.ToList())
            }
            .Where(group => group.InvoiceIds.Count > 0)
            .ToList();

    private IQueryable<RiskInvoice> Project(IQueryable<Invoice> invoices) =>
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
                invoice.AuditStatus)
            {
                PaymentConfirmation = _dbContext.InvoicePaymentConfirmations
                    .Where(confirmation => !confirmation.Deleted && confirmation.InvoiceId == invoice.Id)
                    .Select(confirmation => (PaymentConfirmationStatus?)confirmation.Status)
                    .FirstOrDefault() ?? PaymentConfirmationStatus.UNVERIFIED
            });
}
