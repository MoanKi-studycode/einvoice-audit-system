using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Validation;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Reports;

public interface IReportExportService
{
    Task<BinaryFileResponse> ExportExcelAsync(ReportExportQuery query, CancellationToken cancellationToken = default);
}

public sealed class ReportExportService : IReportExportService
{
    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IExcelReportGenerator _excelReportGenerator;
    private readonly IDataMaskingService _dataMaskingService;
    private readonly IAuditLogService _auditLogService;
    private readonly InvoiceLineLoader _lineLoader;
    private readonly IValidator<ReportExportQuery> _validator;

    public ReportExportService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        IExcelReportGenerator excelReportGenerator,
        IDataMaskingService dataMaskingService,
        IAuditLogService auditLogService,
        InvoiceLineLoader lineLoader,
        IValidator<ReportExportQuery> validator)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _excelReportGenerator = excelReportGenerator;
        _dataMaskingService = dataMaskingService;
        _auditLogService = auditLogService;
        _lineLoader = lineLoader;
        _validator = validator;
    }

    public async Task<BinaryFileResponse> ExportExcelAsync(
        ReportExportQuery query,
        CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated || _currentUser.CompanyId is not { } companyId || _currentUser.UserId is not { } userId)
        {
            throw new UnauthorizedDomainException("Authenticated user context is required.");
        }

        await ValidationHelper.ValidateAndThrowDomainAsync(_validator, query, cancellationToken);
        ReportExportFormats.TryParse(query.Format, out var format);

        var company = await _dbContext.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
            ?? throw new NotFoundException("Company profile was not found.", "COMPANY_NOT_FOUND");
        var settings = CompanySettings.Parse(company.SettingsJson);
        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);
        if (format.RequiresUnmaskedData() && shouldMask)
        {
            throw new ForbiddenDomainException(
                "Bảng kê theo thuế suất và bảng kê chi tiết dòng hàng cần mã số thuế đầy đủ, nên không xuất được cho tài khoản đang bị che dữ liệu.",
                "REPORT_FORMAT_REQUIRES_UNMASKED_DATA");
        }

        var (fromDate, toDate) = ReportPeriod.Resolve(query.FromDate, query.ToDate);
        var scope = format == ReportExportFormat.STANDARD
            ? _dbContext.Invoices.AsNoTracking().WhereLifecycleActive()
            : _dbContext.Invoices.AsNoTracking().WhereCountedInTotals();
        scope = scope.Where(i => i.CompanyId == companyId && i.IssueDate >= fromDate && i.IssueDate <= toDate);
        if (query.Direction.HasValue)
        {
            scope = scope.Where(i => i.Direction == query.Direction.Value);
        }

        if (query.OnlyVerified)
        {
            scope = scope.Where(i => i.AuditStatus == AuditStatus.VERIFIED);
        }

        var invoices = await scope
            .OrderBy(i => i.IssueDate)
            .ThenBy(i => i.InvoiceNumber)
            .ToListAsync(cancellationToken);

        var nowUtc = DateTimeOffset.UtcNow;
        var maskedCompanyTaxCode = _dataMaskingService.MaskTaxCode(company.TaxCode, shouldMask) ?? company.TaxCode;
        var content = format switch
        {
            ReportExportFormat.VAT_RATE_SUMMARY => _excelReportGenerator.GenerateVatRateSummary(
                await BuildVatRateSummaryAsync(company, invoices, query, fromDate, toDate, settings, nowUtc, cancellationToken)),
            ReportExportFormat.LINE_ITEMS => _excelReportGenerator.GenerateLineItems(
                await BuildLineItemsAsync(invoices, cancellationToken)),
            _ => _excelReportGenerator.GenerateInvoiceStatement(
                BuildStandard(company.Name, maskedCompanyTaxCode, invoices, query, fromDate, toDate, shouldMask, nowUtc))
        };

        var directionSegment = query.Direction switch
        {
            InvoiceDirection.INPUT => "DauVao",
            InvoiceDirection.OUTPUT => "DauRa",
            _ => "TatCa"
        };
        var scopeSegment = query.OnlyVerified ? "DaXacThuc" : "TatCaTrangThai";
        var prefix = format switch
        {
            ReportExportFormat.VAT_RATE_SUMMARY => "BangKeDoiChieuThueSuat",
            ReportExportFormat.LINE_ITEMS => "BangKeChiTietDongHang",
            _ => "BangKeHoaDon"
        };
        var nowVn = nowUtc.ToOffset(TimeSpan.FromHours(7));
        var fileName = $"{prefix}_{directionSegment}_{fromDate:yyyyMMdd}-{toDate:yyyyMMdd}_{scopeSegment}_{nowVn:yyyyMMdd_HHmm}.xlsx";

        await _auditLogService.WriteAsync(
            companyId,
            userId,
            "DOWNLOAD",
            "ReportExcel",
            null,
            new
            {
                format = format.ToString(),
                direction = query.Direction?.ToString(),
                fromDate = fromDate.ToString("yyyy-MM-dd"),
                toDate = toDate.ToString("yyyy-MM-dd"),
                onlyVerified = query.OnlyVerified,
                rowCount = invoices.Count
            },
            _currentUser.IpAddress,
            cancellationToken);

        return new BinaryFileResponse(content, ExcelContentType, fileName);
    }

    private ExcelReportData BuildStandard(
        string companyName,
        string companyTaxCode,
        IReadOnlyList<Invoice> invoices,
        ReportExportQuery query,
        DateOnly fromDate,
        DateOnly toDate,
        bool shouldMask,
        DateTimeOffset nowUtc)
    {
        var rows = invoices.Select((inv, idx) => new ExcelReportRow(
            Index: idx + 1,
            Direction: inv.Direction.ToString(),
            TemplateCode: inv.TemplateCode,
            SerialCode: inv.SerialCode,
            InvoiceNumber: inv.InvoiceNumber,
            IssueDate: inv.IssueDate,
            SellerTaxCode: _dataMaskingService.MaskTaxCode(inv.SellerTaxCode, shouldMask) ?? inv.SellerTaxCode,
            SellerName: inv.SellerName,
            BuyerTaxCode: _dataMaskingService.MaskTaxCode(inv.BuyerTaxCode, shouldMask),
            BuyerName: inv.BuyerName,
            Mccqt: inv.Mccqt,
            CurrencyCode: inv.CurrencyCode,
            ExchangeRate: inv.ExchangeRate,
            TotalAmountOriginal: inv.TotalAmount,
            TotalBeforeTaxVnd: inv.TotalBeforeTaxVnd,
            TotalDiscountVnd: inv.TotalDiscountVnd,
            TotalVatVnd: inv.TotalVatVnd,
            TotalAmountVnd: inv.TotalAmountVnd,
            LifecycleStatus: inv.LifecycleStatus.ToString(),
            AuditStatus: inv.AuditStatus.ToString())).ToList();

        return new ExcelReportData(
            CompanyName: companyName,
            CompanyTaxCode: companyTaxCode,
            Direction: query.Direction?.ToString(),
            FromDate: fromDate,
            ToDate: toDate,
            OnlyVerified: query.OnlyVerified,
            GeneratedAtUtc: nowUtc,
            Rows: rows);
    }

    private async Task<VatRateSummaryReportData> BuildVatRateSummaryAsync(
        Company company,
        IReadOnlyList<Invoice> invoices,
        ReportExportQuery query,
        DateOnly fromDate,
        DateOnly toDate,
        CompanySettings settings,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        var lines = await _lineLoader.LoadAsync(invoices.Select(i => i.Id).ToList(), cancellationToken);
        var confirmations = await LoadConfirmationsAsync(invoices, cancellationToken);
        var directions = query.Direction is { } direction
            ? new[] { direction }
            : new[] { InvoiceDirection.OUTPUT, InvoiceDirection.INPUT };

        var sheets = directions.Select(sheetDirection =>
        {
            var rows = new List<VatRateSummaryRow>();
            foreach (var invoice in invoices.Where(i => i.Direction == sheetDirection))
            {
                var set = lines[invoice.Id];
                var allocation = VatRateAllocator.Allocate(
                    new VatRateAllocationInput(
                        invoice.CurrencyCode,
                        invoice.ExchangeRate,
                        invoice.TotalBeforeTax,
                        invoice.TotalVat,
                        invoice.TotalBeforeTaxVnd,
                        invoice.TotalVatVnd,
                        set.Source,
                        set.Lines),
                    settings.RoundingTolerance);
                var note = SummaryNote(invoice, confirmations, allocation.Issue);
                var (partnerName, partnerTaxCode) = Partner(invoice);
                if (allocation.Shares.Count == 0)
                {
                    rows.Add(new VatRateSummaryRow(
                        VatRateGroup.UNCLASSIFIED, VatRateAllocator.UnclassifiedLabel, invoice.SerialCode, invoice.InvoiceNumber,
                        invoice.IssueDate, partnerName, partnerTaxCode, null, null, note));
                    continue;
                }

                rows.AddRange(allocation.Shares.Select(share => new VatRateSummaryRow(
                    share.Group, share.RateLabel, invoice.SerialCode, invoice.InvoiceNumber, invoice.IssueDate,
                    partnerName, partnerTaxCode, share.TaxableVnd, share.VatVnd, note)));
            }

            return new VatRateSummarySheet(sheetDirection, rows);
        }).ToList();

        return new VatRateSummaryReportData(
            company.Name, company.TaxCode, fromDate, toDate, query.OnlyVerified, nowUtc, sheets);
    }

    private async Task<LineItemsReportData> BuildLineItemsAsync(
        IReadOnlyList<Invoice> invoices,
        CancellationToken cancellationToken)
    {
        var lines = await _lineLoader.LoadAsync(invoices.Select(i => i.Id).ToList(), cancellationToken);
        var confirmations = await LoadConfirmationsAsync(invoices, cancellationToken);
        var rows = new List<LineItemsReportRow>();
        foreach (var invoice in invoices)
        {
            var set = lines[invoice.Id];
            var (partnerName, partnerTaxCode) = Partner(invoice);
            var confirmation = ReportExportTexts.PaymentConfirmation(
                invoice.Direction,
                confirmations.GetValueOrDefault(invoice.Id, PaymentConfirmationStatus.UNVERIFIED));
            var rate = VndCurrencyConverter.ResolveStoredRate(invoice.CurrencyCode, invoice.ExchangeRate);

            LineItemsReportRow Row(
                int? lineNo, string nature, string itemName, ExportInvoiceLine? line,
                decimal? lineTotal, decimal? vatAmount, decimal? lineTotalVnd, decimal? vatVnd, string note) => new(
                ReportExportTexts.Direction(invoice.Direction), invoice.SerialCode, invoice.InvoiceNumber, invoice.IssueDate,
                partnerName, partnerTaxCode, ReportExportTexts.AuditStatus(invoice.AuditStatus), confirmation,
                invoice.TemplateCode, invoice.CurrencyCode, lineNo, nature, itemName, line?.ItemCode, line?.Unit,
                line?.Quantity, line?.UnitPrice, line?.DiscountAmount, lineTotal, line?.VatRate, vatAmount, rate,
                lineTotalVnd, vatVnd, note);

            if (set.Source == InvoiceLineSource.NONE)
            {
                rows.Add(Row(null, string.Empty, ReportExportTexts.NoLinesItemName, null, null, null,
                    invoice.TotalBeforeTaxVnd, invoice.TotalVatVnd, ReportExportTexts.NoLinesNote));
                continue;
            }

            decimal taxableSum = 0m;
            decimal vatSum = 0m;
            var allConverted = true;
            foreach (var line in set.Lines)
            {
                var taxableVnd = line.IsNote ? null : VndCurrencyConverter.ToVnd(line.SignedLineTotal, invoice.CurrencyCode, invoice.ExchangeRate);
                var vatVnd = line.IsNote ? null : VndCurrencyConverter.ToVnd(line.SignedVatAmount, invoice.CurrencyCode, invoice.ExchangeRate);
                var converted = line.IsNote || (taxableVnd.HasValue && vatVnd.HasValue);
                allConverted &= converted;
                taxableSum += taxableVnd ?? 0m;
                vatSum += vatVnd ?? 0m;
                rows.Add(Row(line.LineNo, ReportExportTexts.Nature(line.Nature), line.ItemName, line,
                    line.IsNote ? line.LineTotal : line.SignedLineTotal, line.IsNote ? line.VatAmount : line.SignedVatAmount,
                    taxableVnd, vatVnd, ReportExportTexts.LineNote(set.Source, line, converted)));
            }

            if (allConverted && invoice.TotalBeforeTaxVnd is { } declaredTaxable && invoice.TotalVatVnd is { } declaredVat &&
                (declaredTaxable != taxableSum || declaredVat != vatSum))
            {
                rows.Add(Row(null, ReportExportTexts.ResidualNature, ReportExportTexts.ResidualItemName, null, null, null,
                    declaredTaxable - taxableSum, declaredVat - vatSum, ReportExportTexts.ResidualNote));
            }
        }

        return new LineItemsReportData(rows);
    }

    private async Task<Dictionary<Guid, PaymentConfirmationStatus>> LoadConfirmationsAsync(
        IReadOnlyList<Invoice> invoices,
        CancellationToken cancellationToken)
    {
        var inputIds = invoices.Where(i => i.Direction == InvoiceDirection.INPUT).Select(i => i.Id).ToList();
        if (inputIds.Count == 0)
        {
            return new Dictionary<Guid, PaymentConfirmationStatus>();
        }

        return await _dbContext.InvoicePaymentConfirmations
            .AsNoTracking()
            .Where(c => !c.Deleted && inputIds.Contains(c.InvoiceId))
            .ToDictionaryAsync(c => c.InvoiceId, c => c.Status, cancellationToken);
    }

    private static string SummaryNote(
        Invoice invoice,
        IReadOnlyDictionary<Guid, PaymentConfirmationStatus> confirmations,
        VatRateAllocationIssue issue)
    {
        var notes = new List<string>();
        if (invoice.Direction == InvoiceDirection.INPUT)
        {
            notes.Add("Chứng từ thanh toán: " + ReportExportTexts.PaymentConfirmation(
                invoice.Direction,
                confirmations.GetValueOrDefault(invoice.Id, PaymentConfirmationStatus.UNVERIFIED)));
        }

        if (ReportExportTexts.AuditNote(invoice.AuditStatus) is { } auditNote)
        {
            notes.Add(auditNote);
        }

        if (ReportExportTexts.Issue(issue) is { } issueNote)
        {
            notes.Add(issueNote);
        }

        return string.Join("; ", notes);
    }

    private static (string Name, string? TaxCode) Partner(Invoice invoice) =>
        invoice.Direction == InvoiceDirection.INPUT
            ? (invoice.SellerName, invoice.SellerTaxCode)
            : (invoice.BuyerName ?? string.Empty, invoice.BuyerTaxCode);
}
