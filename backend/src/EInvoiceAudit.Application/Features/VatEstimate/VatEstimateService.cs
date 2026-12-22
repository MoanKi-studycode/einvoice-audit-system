using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Validation;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Application.Features.TaxRisk;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.VatEstimate;

public sealed class VatEstimateService : IVatEstimateService
{
    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IDataMaskingService _dataMaskingService;
    private readonly IValidator<VatEstimateQuery> _validator;

    public VatEstimateService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        IDataMaskingService dataMaskingService,
        IValidator<VatEstimateQuery> validator)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _dataMaskingService = dataMaskingService;
        _validator = validator;
    }

    public async Task<VatEstimateResponse> GetEstimateAsync(
        VatEstimateQuery query,
        CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated || _currentUser.CompanyId is not { } companyId)
        {
            throw new UnauthorizedDomainException("Authenticated user context is required.");
        }

        await ValidationHelper.ValidateAndThrowDomainAsync(_validator, query, cancellationToken);
        var year = query.Year!.Value;
        var periodType = query.PeriodType!.Value;
        var (fromDate, toDate) = VatEstimatePeriod.Resolve(year, periodType, query.Period);

        var company = await _dbContext.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
            ?? throw new NotFoundException("Company profile was not found.", "COMPANY_NOT_FOUND");
        var settings = CompanySettings.Parse(company.SettingsJson);
        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);

        var invoices = await LoadAsync(companyId, fromDate, toDate, cancellationToken);
        var carried = query.VatCarriedForwardVnd ?? 0m;
        var result = VatEstimateCalculator.Calculate(invoices, settings.Risk, settings.EffectiveVatMethod, carried);

        var selected = query.Group ?? VatEstimateGroup.PENDING;
        var members = result.Invoices
            .Where(invoice => invoice.Group == selected)
            .OrderBy(invoice => invoice.Invoice.IssueDate)
            .ThenBy(invoice => invoice.Invoice.SerialCode, StringComparer.Ordinal)
            .ThenBy(invoice => invoice.Invoice.InvoiceNumber, StringComparer.Ordinal)
            .ToList();

        return new VatEstimateResponse(
            Year: year,
            PeriodType: periodType.ToString(),
            Period: query.Period,
            FromDate: fromDate,
            ToDate: toDate,
            VatMethod: settings.EffectiveVatMethod.ToString(),
            VatMethodConfigured: settings.VatMethod.HasValue,
            Applicable: result.Applicable,
            CashlessThresholdVnd: settings.Risk.CashlessThresholdVnd,
            OutputVatVnd: result.OutputVatVnd,
            EligibleVatVnd: result.EligibleVatVnd,
            ConfirmedVatVnd: result.ConfirmedVatVnd,
            PendingVatVnd: result.PendingVatVnd,
            ExcludedVatVnd: result.ExcludedVatVnd,
            CarriedForwardVnd: result.CarriedForwardVnd,
            DeductibleVatVnd: result.DeductibleVatVnd,
            DifferenceVnd: result.DifferenceVnd,
            PayableVnd: result.PayableVnd,
            CreditCarriedForwardVnd: result.CreditCarriedForwardVnd,
            ScenarioDifferenceVnd: result.ScenarioDifferenceVnd,
            ScenarioPayableVnd: result.ScenarioPayableVnd,
            ScenarioCreditCarriedForwardVnd: result.ScenarioCreditCarriedForwardVnd,
            WarningInvoiceCount: result.WarningInvoiceCount,
            Groups: result.Groups
                .Select(group => new VatEstimateGroupDto(group.Group.ToString(), group.Count, group.VatVnd, group.AmountVnd))
                .ToList(),
            ReasonCounts: result.Invoices
                .GroupBy(invoice => (invoice.Group, invoice.Reason, invoice.Invoice.Direction))
                .OrderBy(group => group.Key.Group)
                .ThenBy(group => group.Key.Reason)
                .ThenBy(group => group.Key.Direction)
                .Select(group => new VatEstimateReasonCountDto(
                    group.Key.Group.ToString(),
                    group.Key.Reason.ToString(),
                    group.Key.Direction.ToString(),
                    group.Count()))
                .ToList(),
            SelectedGroup: selected.ToString(),
            Items: members
                .Skip(Paging.Offset(query.Page, query.PageSize))
                .Take(query.PageSize)
                .Select(invoice => Map(invoice, shouldMask))
                .ToList(),
            TotalCount: members.Count,
            Page: query.Page,
            PageSize: query.PageSize,
            Disclaimer: VatEstimateTexts.Disclaimer,
            DashboardNote: VatEstimateTexts.DashboardNote,
            NotApplicableReason: result.Applicable ? null : VatEstimateTexts.DirectMethod,
            Limitations: VatEstimateTexts.Limitations,
            LegalBases: LegalBasisCatalog.Resolve(RiskRule.TAX_CASHLESS_SINGLE, toDate)
                .Concat(LegalBasisCatalog.Resolve(RiskRule.TAX_SPLIT_INVOICE_DAY, toDate))
                .Distinct()
                .ToList());
    }

    private async Task<List<VatEstimateInvoice>> LoadAsync(
        Guid companyId,
        DateOnly fromDate,
        DateOnly toDate,
        CancellationToken cancellationToken) =>
        await _dbContext.Invoices
            .AsNoTracking()
            .Where(invoice => invoice.CompanyId == companyId &&
                              invoice.IssueDate >= fromDate &&
                              invoice.IssueDate <= toDate)
            .WhereLifecycleActive()
            .Select(invoice => new VatEstimateInvoice(
                invoice.Id,
                invoice.Direction,
                invoice.TemplateCode,
                invoice.SerialCode,
                invoice.InvoiceNumber,
                invoice.IssueDate,
                invoice.PaymentMethod,
                invoice.SellerTaxCode,
                invoice.SellerName,
                invoice.BuyerTaxCode,
                invoice.BuyerName,
                invoice.TotalAmountVnd,
                invoice.TotalVatVnd,
                invoice.LifecycleStatus,
                invoice.AuditStatus,
                _dbContext.InvoicePaymentConfirmations
                    .Where(confirmation => !confirmation.Deleted && confirmation.InvoiceId == invoice.Id)
                    .Select(confirmation => (PaymentConfirmationStatus?)confirmation.Status)
                    .FirstOrDefault() ?? PaymentConfirmationStatus.UNVERIFIED))
            .ToListAsync(cancellationToken);

    private VatEstimateInvoiceDto Map(ClassifiedVatInvoice classified, bool shouldMask)
    {
        var invoice = classified.Invoice;
        var isInput = invoice.Direction == InvoiceDirection.INPUT;
        var partnerName = isInput ? invoice.SellerName : invoice.BuyerName;
        var partnerTaxCode = isInput ? invoice.SellerTaxCode : invoice.BuyerTaxCode;
        return new VatEstimateInvoiceDto(
            Id: invoice.Id,
            Direction: invoice.Direction.ToString(),
            TemplateCode: invoice.TemplateCode,
            SerialCode: invoice.SerialCode,
            InvoiceNumber: invoice.InvoiceNumber,
            IssueDate: invoice.IssueDate,
            PartnerName: _dataMaskingService.MaskText(partnerName, shouldMask),
            PartnerTaxCode: _dataMaskingService.MaskTaxCode(partnerTaxCode, shouldMask),
            TotalAmountVnd: invoice.TotalAmountVnd,
            TotalVatVnd: invoice.TotalVatVnd,
            AuditStatus: invoice.AuditStatus.ToString(),
            PaymentMethod: invoice.PaymentMethod,
            PaymentConfirmationStatus: invoice.PaymentConfirmation.ToString(),
            Group: classified.Group.ToString(),
            Reason: classified.Reason.ToString());
    }
}
