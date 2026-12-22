using System.Globalization;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Application.Features.PriceHistory;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Reports;

public sealed class ReportService : IReportService
{
    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IDataMaskingService _dataMaskingService;

    public ReportService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        IDataMaskingService dataMaskingService)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _dataMaskingService = dataMaskingService;
    }

    public async Task<ReportSummaryResponse> GetSummaryAsync(
        ReportSummaryQuery query,
        CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();
        var (company, settings) = await GetCompanyAndSettingsAsync(companyId, cancellationToken);
        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);

        var (fromDate, toDate) = ReportPeriod.Resolve(query.FromDate, query.ToDate);

        var periodQuery = _dbContext.Invoices
            .AsNoTracking()
            .WhereLifecycleActive()
            .Where(i => i.CompanyId == companyId &&
                        i.IssueDate >= fromDate &&
                        i.IssueDate <= toDate);

        if (query.Direction.HasValue)
        {
            periodQuery = periodQuery.Where(i => i.Direction == query.Direction.Value);
        }

        var activeInvoices = await periodQuery
            .Include(i => i.Items)
            .ToListAsync(cancellationToken);
        var periodInvoices = activeInvoices.Where(i => i.AuditStatus != AuditStatus.INVALID).ToList();

        var convertedInvoices = periodInvoices.Where(i => i.HasVndConversion).ToList();
        var unconvertedInvoiceCount = periodInvoices.Count - convertedInvoices.Count;
        var totalBeforeTax = convertedInvoices.Sum(i => i.TotalBeforeTaxVnd ?? 0m);
        var totalVat = convertedInvoices.Sum(i => i.TotalVatVnd ?? 0m);
        var totalAmount = convertedInvoices.Sum(i => i.TotalAmountVnd ?? 0m);

        var totalsByStatus = activeInvoices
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
            toDate,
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

    private async Task<IReadOnlyList<PriceAnomalyDto>> DetectPriceAnomaliesAsync(
        Guid companyId,
        InvoiceDirection? direction,
        DateOnly fromDate,
        DateOnly toDate,
        IReadOnlyList<Invoice> periodInvoices,
        decimal thresholdPct,
        bool shouldMask,
        CancellationToken cancellationToken)
    {
        var points = await PriceHistoryReader.LoadAsync(_dbContext, companyId, direction, fromDate, toDate, cancellationToken);
        return PriceSpikeDetector.Detect(points, fromDate, thresholdPct).Spikes
            .Join(
                periodInvoices,
                spike => spike.Point.InvoiceId,
                invoice => invoice.Id,
                (spike, invoice) => new PriceAnomalyDto(
                    InvoiceId: invoice.Id,
                    InvoiceNumber: invoice.InvoiceNumber,
                    SerialCode: invoice.SerialCode,
                    IssueDate: invoice.IssueDate,
                    SellerTaxCode: _dataMaskingService.MaskTaxCode(invoice.SellerTaxCode, shouldMask) ?? invoice.SellerTaxCode,
                    SellerName: invoice.SellerName,
                    ItemName: spike.Point.ItemName,
                    CurrentUnitPrice: spike.Point.UnitPriceVnd,
                    BaselineMedianPrice: Math.Round(spike.MedianPriceVnd, 2, MidpointRounding.AwayFromZero),
                    SpikePercent: spike.ChangePercent))
            .Take(50)
            .ToList();
    }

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
