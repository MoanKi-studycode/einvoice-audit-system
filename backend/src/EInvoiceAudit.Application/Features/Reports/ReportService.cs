using System.Globalization;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Reports;

public sealed class ReportService : IReportService
{
    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IExcelReportGenerator _excelReportGenerator;
    private readonly IDataMaskingService _dataMaskingService;
    private readonly IAuditLogService _auditLogService;

    public ReportService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        IExcelReportGenerator excelReportGenerator,
        IDataMaskingService dataMaskingService,
        IAuditLogService auditLogService)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _excelReportGenerator = excelReportGenerator;
        _dataMaskingService = dataMaskingService;
        _auditLogService = auditLogService;
    }

    public async Task<ReportSummaryResponse> GetSummaryAsync(
        ReportSummaryQuery query,
        CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();
        var (company, settings) = await GetCompanyAndSettingsAsync(companyId, cancellationToken);
        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);

        var (fromDate, toDate) = ResolveDateRange(query.FromDate, query.ToDate);

        var periodQuery = _dbContext.Invoices
            .AsNoTracking()
            .Where(i => i.CompanyId == companyId &&
                        !i.Deleted &&
                        i.LifecycleStatus != LifecycleStatus.REPLACED &&
                        i.LifecycleStatus != LifecycleStatus.CANCELLED &&
                        i.IssueDate >= fromDate &&
                        i.IssueDate <= toDate);

        if (query.Direction.HasValue)
        {
            periodQuery = periodQuery.Where(i => i.Direction == query.Direction.Value);
        }

        var periodInvoices = await periodQuery
            .Include(i => i.Items)
            .ToListAsync(cancellationToken);

        var convertedInvoices = periodInvoices.Where(i => i.HasVndConversion).ToList();
        var unconvertedInvoiceCount = periodInvoices.Count - convertedInvoices.Count;
        var totalBeforeTax = convertedInvoices.Sum(i => i.TotalBeforeTaxVnd ?? 0m);
        var totalVat = convertedInvoices.Sum(i => i.TotalVatVnd ?? 0m);
        var totalAmount = convertedInvoices.Sum(i => i.TotalAmountVnd ?? 0m);

        var totalsByStatus = periodInvoices
            .GroupBy(i => i.AuditStatus)
            .OrderBy(g => g.Key)
            .Select(g => new StatusBreakdownDto(
                Status: g.Key.ToString(),
                Count: g.Count(),
                TotalAmount: g.Sum(x => x.TotalAmountVnd ?? 0m)))
            .ToList();

        var monthlyTrend = periodInvoices
            .GroupBy(i => new { i.IssueDate.Year, i.IssueDate.Month })
            .OrderBy(g => g.Key.Year)
            .ThenBy(g => g.Key.Month)
            .Select(g => new MonthlyTrendPointDto(
                Month: $"{g.Key.Year:D4}-{g.Key.Month:D2}",
                InvoiceCount: g.Count(),
                TotalBeforeTax: g.Sum(x => x.TotalBeforeTaxVnd ?? 0m),
                TotalVat: g.Sum(x => x.TotalVatVnd ?? 0m),
                TotalAmount: g.Sum(x => x.TotalAmountVnd ?? 0m)))
            .ToList();

        var topPartners = periodInvoices
            .GroupBy(i =>
            {
                var useBuyer = query.Direction == InvoiceDirection.OUTPUT && !string.IsNullOrWhiteSpace(i.BuyerTaxCode);
                var tax = useBuyer ? i.BuyerTaxCode! : i.SellerTaxCode;
                var name = useBuyer ? (i.BuyerName ?? i.BuyerTaxCode!) : i.SellerName;
                return new { Tax = tax, Name = name };
            })
            .Select(g => new TopPartnerDto(
                PartnerTaxCode: _dataMaskingService.MaskTaxCode(g.Key.Tax, shouldMask) ?? g.Key.Tax,
                PartnerName: g.Key.Name,
                InvoiceCount: g.Count(),
                TotalAmount: g.Sum(x => x.TotalAmountVnd ?? 0m)))
            .OrderByDescending(p => p.TotalAmount)
            .Take(10)
            .ToList();

        var priceAnomalies = await DetectPriceAnomaliesAsync(
            companyId,
            query.Direction,
            fromDate,
            periodInvoices,
            settings.PriceSpikeThresholdPct,
            shouldMask,
            cancellationToken);

        var expiringCertAlerts = await DetectExpiringCertificatesAsync(
            company,
            settings.EffectiveCertExpiryAlertDays,
            shouldMask,
            cancellationToken);

        return new ReportSummaryResponse(
            FromDate: fromDate,
            ToDate: toDate,
            Direction: query.Direction?.ToString(),
            TotalInvoices: periodInvoices.Count,
            TotalBeforeTax: totalBeforeTax,
            TotalVat: totalVat,
            TotalAmount: totalAmount,
            UnconvertedInvoiceCount: unconvertedInvoiceCount,
            TotalsByStatus: totalsByStatus,
            MonthlyTrend: monthlyTrend,
            TopPartners: topPartners,
            PriceAnomalies: priceAnomalies,
            ExpiringCertAlerts: expiringCertAlerts);
    }

    public async Task<BinaryFileResponse> ExportExcelAsync(
        ReportExportQuery query,
        CancellationToken cancellationToken = default)
    {
        var (companyId, userId) = RequireAuthenticatedContext();
        var (company, settings) = await GetCompanyAndSettingsAsync(companyId, cancellationToken);
        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);

        var (fromDate, toDate) = ResolveDateRange(query.FromDate, query.ToDate);

        var invoiceQuery = _dbContext.Invoices
            .AsNoTracking()
            .Where(i => i.CompanyId == companyId &&
                        !i.Deleted &&
                        i.LifecycleStatus != LifecycleStatus.REPLACED &&
                        i.LifecycleStatus != LifecycleStatus.CANCELLED &&
                        i.IssueDate >= fromDate &&
                        i.IssueDate <= toDate);

        if (query.Direction.HasValue)
        {
            invoiceQuery = invoiceQuery.Where(i => i.Direction == query.Direction.Value);
        }

        if (query.OnlyVerified)
        {
            invoiceQuery = invoiceQuery.Where(i => i.AuditStatus == AuditStatus.VERIFIED);
        }

        var invoices = await invoiceQuery
            .OrderBy(i => i.IssueDate)
            .ThenBy(i => i.InvoiceNumber)
            .ToListAsync(cancellationToken);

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

        var nowUtc = DateTimeOffset.UtcNow;
        var excelBytes = _excelReportGenerator.GenerateInvoiceStatement(new ExcelReportData(
            CompanyName: company.Name,
            CompanyTaxCode: _dataMaskingService.MaskTaxCode(company.TaxCode, shouldMask) ?? company.TaxCode,
            Direction: query.Direction?.ToString(),
            FromDate: fromDate,
            ToDate: toDate,
            OnlyVerified: query.OnlyVerified,
            GeneratedAtUtc: nowUtc,
            Rows: rows));

        var directionSegment = query.Direction switch
        {
            InvoiceDirection.INPUT => "DauVao",
            InvoiceDirection.OUTPUT => "DauRa",
            _ => "TatCa"
        };
        var scopeSegment = query.OnlyVerified ? "DaXacThuc" : "TatCaTrangThai";
        var nowVn = nowUtc.ToOffset(TimeSpan.FromHours(7));
        var fileName = $"BangKeHoaDon_{directionSegment}_{fromDate:yyyyMMdd}-{toDate:yyyyMMdd}_{scopeSegment}_{nowVn:yyyyMMdd_HHmm}.xlsx";

        await _auditLogService.WriteAsync(
            companyId,
            userId,
            "DOWNLOAD",
            "ReportExcel",
            null,
            new
            {
                direction = query.Direction?.ToString(),
                fromDate = fromDate.ToString("yyyy-MM-dd"),
                toDate = toDate.ToString("yyyy-MM-dd"),
                onlyVerified = query.OnlyVerified,
                rowCount = rows.Count
            },
            _currentUser.IpAddress,
            cancellationToken);

        return new BinaryFileResponse(
            excelBytes,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            fileName);
    }

    private async Task<IReadOnlyList<PriceAnomalyDto>> DetectPriceAnomaliesAsync(
        Guid companyId,
        InvoiceDirection? direction,
        DateOnly fromDate,
        List<Invoice> periodInvoices,
        decimal thresholdPct,
        bool shouldMask,
        CancellationToken cancellationToken)
    {
        if (periodInvoices.Count == 0)
        {
            return Array.Empty<PriceAnomalyDto>();
        }

        var sellerTaxCodes = periodInvoices
            .Select(i => i.SellerTaxCode)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var historyQuery = _dbContext.InvoiceItems
            .AsNoTracking()
            .Where(item => item.Invoice.CompanyId == companyId &&
                           !item.Invoice.Deleted &&
                           item.Invoice.LifecycleStatus != LifecycleStatus.REPLACED &&
                           item.Invoice.LifecycleStatus != LifecycleStatus.CANCELLED &&
                           item.Invoice.IssueDate < fromDate &&
                           sellerTaxCodes.Contains(item.Invoice.SellerTaxCode) &&
                           item.UnitPrice > 0m);

        if (direction.HasValue)
        {
            historyQuery = historyQuery.Where(item => item.Invoice.Direction == direction.Value);
        }

        var historicalItems = await historyQuery
            .Select(item => new
            {
                item.Invoice.SellerTaxCode,
                item.Invoice.CurrencyCode,
                item.Invoice.ExchangeRate,
                item.ItemName,
                item.UnitPrice
            })
            .ToListAsync(cancellationToken);

        var priorBaseline = historicalItems
            .Select(x => new
            {
                x.SellerTaxCode,
                x.ItemName,
                UnitPriceVnd = ToVndUnitPrice(x.UnitPrice, x.CurrencyCode, x.ExchangeRate)
            })
            .Where(x => x.UnitPriceVnd.HasValue)
            .GroupBy(x => BuildPriceKey(x.SellerTaxCode, x.ItemName), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Average(x => x.UnitPriceVnd!.Value), StringComparer.Ordinal);

        var inPeriodEntries = periodInvoices
            .SelectMany(inv => inv.Items
                .Where(item => item.UnitPrice > 0m && !string.IsNullOrWhiteSpace(item.ItemName))
                .Select(item => new
                {
                    Invoice = inv,
                    Item = item,
                    UnitPriceVnd = ToVndUnitPrice(item.UnitPrice, inv.CurrencyCode, inv.ExchangeRate),
                    Key = BuildPriceKey(inv.SellerTaxCode, item.ItemName)
                }))
            .Where(e => e.UnitPriceVnd.HasValue)
            .OrderBy(e => e.Invoice.IssueDate)
            .ThenBy(e => e.Invoice.CreatedDate)
            .ToList();

        var anomalies = new List<PriceAnomalyDto>();
        foreach (var entry in inPeriodEntries)
        {
            decimal? baselineAvg = null;
            if (priorBaseline.TryGetValue(entry.Key, out var priorAvg) && priorAvg > 0m)
            {
                baselineAvg = priorAvg;
            }
            else
            {
                var earlierPrices = inPeriodEntries
                    .Where(other => other.Key == entry.Key && other.Invoice.IssueDate < entry.Invoice.IssueDate)
                    .Select(other => other.UnitPriceVnd!.Value)
                    .ToList();

                if (earlierPrices.Count > 0)
                {
                    baselineAvg = earlierPrices.Average();
                }
            }

            if (!baselineAvg.HasValue || baselineAvg.Value <= 0m)
            {
                continue;
            }

            var spikePct = Math.Round(
                (entry.UnitPriceVnd!.Value - baselineAvg.Value) / baselineAvg.Value * 100m,
                2,
                MidpointRounding.AwayFromZero);

            if (spikePct > thresholdPct)
            {
                anomalies.Add(new PriceAnomalyDto(
                    InvoiceId: entry.Invoice.Id,
                    InvoiceNumber: entry.Invoice.InvoiceNumber,
                    SerialCode: entry.Invoice.SerialCode,
                    IssueDate: entry.Invoice.IssueDate,
                    SellerTaxCode: _dataMaskingService.MaskTaxCode(entry.Invoice.SellerTaxCode, shouldMask) ?? entry.Invoice.SellerTaxCode,
                    SellerName: entry.Invoice.SellerName,
                    ItemName: entry.Item.ItemName,
                    CurrentUnitPrice: entry.UnitPriceVnd!.Value,
                    BaselineAveragePrice: Math.Round(baselineAvg.Value, 2, MidpointRounding.AwayFromZero),
                    SpikePercent: spikePct));
            }
        }

        return anomalies
            .OrderByDescending(a => a.SpikePercent)
            .ThenByDescending(a => a.IssueDate)
            .Take(50)
            .ToList();
    }

    private static decimal? ToVndUnitPrice(decimal unitPrice, string currencyCode, decimal? exchangeRate) =>
        VndCurrencyConverter.ResolveEffectiveRate(currencyCode, exchangeRate) is { } rate
            ? Math.Round(unitPrice * rate, 2, MidpointRounding.AwayFromZero)
            : null;

    private async Task<IReadOnlyList<ExpiringCertAlertDto>> DetectExpiringCertificatesAsync(
        Company company,
        IReadOnlyList<int> alertDays,
        bool shouldMask,
        CancellationToken cancellationToken)
    {
        var maxAlertDay = alertDays.Count > 0 ? alertDays.Max() : 30;
        var sortedThresholds = alertDays.OrderBy(d => d).ToList();
        var nowUtc = DateTimeOffset.UtcNow;

        var outgoingChecks = await _dbContext.AuditChecks
            .AsNoTracking()
            .Where(c => c.Invoice.CompanyId == company.Id &&
                        !c.Invoice.Deleted &&
                        c.Invoice.Direction == InvoiceDirection.OUTPUT &&
                        (c.CheckCode == AuditCheckCode.SIGNATURE || c.CheckCode == AuditCheckCode.SIGNING_TIME) &&
                        c.DetailsJson != null)
            .Select(c => new
            {
                c.InvoiceId,
                c.CheckCode,
                c.DetailsJson,
                c.Invoice.SigningTime,
                c.Invoice.IssueDate
            })
            .ToListAsync(cancellationToken);

        var certsByKey = new Dictionary<string, CertCandidate>(StringComparer.OrdinalIgnoreCase);

        foreach (var invoiceGroup in outgoingChecks.GroupBy(x => x.InvoiceId))
        {
            string? thumbprint = null;
            string? serial = null;
            string? subject = null;
            string? commonName = null;
            DateTimeOffset? notAfterUtc = null;

            var firstCheck = invoiceGroup.First();
            var invoiceUsedAtUtc = firstCheck.SigningTime?.ToUniversalTime()
                ?? new DateTimeOffset(firstCheck.IssueDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

            foreach (var check in invoiceGroup)
            {
                if (string.IsNullOrWhiteSpace(check.DetailsJson))
                {
                    continue;
                }

                try
                {
                    using var doc = JsonDocument.Parse(check.DetailsJson);
                    var root = doc.RootElement;

                    thumbprint ??= TryGetString(root, "certThumbprint");
                    serial ??= TryGetString(root, "certSerialNumber");
                    subject ??= TryGetString(root, "certSubject") ?? TryGetString(root, "signerSubject");
                    commonName ??= TryGetString(root, "certCommonName") ?? TryGetString(root, "certificateCommonName");

                    var rawNotAfter = TryGetString(root, "certNotAfterUtc");
                    if (!notAfterUtc.HasValue &&
                        !string.IsNullOrWhiteSpace(rawNotAfter) &&
                        DateTimeOffset.TryParse(rawNotAfter, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedNotAfter))
                    {
                        notAfterUtc = parsedNotAfter.ToUniversalTime();
                    }
                }
                catch (JsonException)
                {
                }
            }

            if (!notAfterUtc.HasValue)
            {
                continue;
            }

            var dedupeKey = thumbprint ?? serial ?? subject ?? $"cert-{notAfterUtc.Value:O}";
            if (!certsByKey.TryGetValue(dedupeKey, out var existing))
            {
                certsByKey[dedupeKey] = new CertCandidate(
                    Thumbprint: thumbprint ?? string.Empty,
                    SerialNumber: serial ?? string.Empty,
                    Subject: subject ?? "Unknown Subject",
                    CommonName: commonName,
                    NotAfterUtc: notAfterUtc.Value,
                    LatestUsedAtUtc: invoiceUsedAtUtc);
            }
            else
            {
                var latestUsed = invoiceUsedAtUtc > existing.LatestUsedAtUtc
                    ? invoiceUsedAtUtc
                    : existing.LatestUsedAtUtc;
                var latestNotAfter = notAfterUtc.Value > existing.NotAfterUtc
                    ? notAfterUtc.Value
                    : existing.NotAfterUtc;

                certsByKey[dedupeKey] = existing with
                {
                    NotAfterUtc = latestNotAfter,
                    LatestUsedAtUtc = latestUsed
                };
            }
        }

        var activeCerts = certsByKey.Values
            .GroupBy(BuildCertSubjectKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .OrderByDescending(c => c.NotAfterUtc)
                .ThenByDescending(c => c.LatestUsedAtUtc)
                .First())
            .ToList();

        var alerts = new List<ExpiringCertAlertDto>();
        foreach (var cert in activeCerts)
        {
            var daysRemaining = (int)Math.Ceiling((cert.NotAfterUtc - nowUtc).TotalDays);
            if (daysRemaining > maxAlertDay)
            {
                continue;
            }

            if (daysRemaining <= 0)
            {
                var hasNewerHealthyCert = activeCerts.Any(other =>
                    !ReferenceEquals(other, cert) &&
                    (int)Math.Ceiling((other.NotAfterUtc - nowUtc).TotalDays) > maxAlertDay &&
                    (other.LatestUsedAtUtc > cert.LatestUsedAtUtc ||
                     (other.LatestUsedAtUtc == cert.LatestUsedAtUtc && other.NotAfterUtc > cert.NotAfterUtc)));

                if (hasNewerHealthyCert)
                {
                    continue;
                }
            }

            var matchedThreshold = sortedThresholds.FirstOrDefault(t => daysRemaining <= t);
            if (matchedThreshold == 0)
            {
                matchedThreshold = maxAlertDay;
            }

            var severity = daysRemaining <= 0
                ? "EXPIRED"
                : daysRemaining <= 7
                    ? "CRITICAL"
                    : daysRemaining <= 14
                        ? "HIGH"
                        : "MEDIUM";

            alerts.Add(new ExpiringCertAlertDto(
                CertificateThumbprint: cert.Thumbprint,
                CertificateSerialNumber: cert.SerialNumber,
                Subject: _dataMaskingService.MaskText(cert.Subject, shouldMask) ?? cert.Subject,
                CommonName: _dataMaskingService.MaskText(cert.CommonName, shouldMask),
                NotAfterUtc: cert.NotAfterUtc,
                DaysRemaining: daysRemaining,
                AlertThresholdDays: matchedThreshold,
                Severity: severity));
        }

        return alerts.OrderBy(a => a.DaysRemaining).ToList();
    }

    private static string BuildCertSubjectKey(CertCandidate cert)
    {
        var raw = !string.IsNullOrWhiteSpace(cert.CommonName)
            ? cert.CommonName
            : cert.Subject;

        if (string.IsNullOrWhiteSpace(raw) ||
            string.Equals(raw.Trim(), "Unknown Subject", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(cert.Thumbprint)
                ? cert.Thumbprint
                : cert.SerialNumber;
        }

        return VietnameseTextNormalizer.NormalizeName(raw);
    }

    private static string BuildPriceKey(string sellerTaxCode, string itemName)
    {
        var normTax = TaxCodeNormalizer.Normalize(sellerTaxCode) ?? sellerTaxCode.Trim();
        var normName = VietnameseTextNormalizer.NormalizeName(itemName);
        return $"{normTax}|{normName}";
    }

    private static string? TryGetString(JsonElement root, string propertyName)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (root.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            var value = prop.GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        return null;
    }

    private static (DateOnly FromDate, DateOnly ToDate) ResolveDateRange(DateOnly? fromDate, DateOnly? toDate)
    {
        var resolvedTo = toDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var resolvedFrom = fromDate ?? new DateOnly(resolvedTo.Year, resolvedTo.Month, 1).AddMonths(-11);

        if (resolvedFrom > resolvedTo)
        {
            throw new DomainException("INVALID_DATE_RANGE", "fromDate must be earlier than or equal to toDate.", 400);
        }

        return (resolvedFrom, resolvedTo);
    }

    private async Task<(Company Company, CompanySettings Settings)> GetCompanyAndSettingsAsync(
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var company = await _dbContext.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
            ?? throw new NotFoundException("Company profile was not found.", "COMPANY_NOT_FOUND");

        return (company, CompanySettings.Parse(company.SettingsJson));
    }

    private (Guid CompanyId, Guid UserId) RequireAuthenticatedContext()
    {
        if (!_currentUser.IsAuthenticated || !_currentUser.CompanyId.HasValue || !_currentUser.UserId.HasValue)
        {
            throw new UnauthorizedDomainException("Authenticated user context is required.");
        }

        return (_currentUser.CompanyId.Value, _currentUser.UserId.Value);
    }

    private sealed record CertCandidate(
        string Thumbprint,
        string SerialNumber,
        string Subject,
        string? CommonName,
        DateTimeOffset NotAfterUtc,
        DateTimeOffset LatestUsedAtUtc);
}
