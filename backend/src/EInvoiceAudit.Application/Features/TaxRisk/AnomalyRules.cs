using System.Globalization;
using EInvoiceAudit.Application.Common.Calendar;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.Features.PriceHistory;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Features.TaxRisk;

public static class AnomalyRules
{
    public const int MinimumVendorInvoices = 5;

    private const int MaxInvoiceNumberDigits = 8;

    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public static IReadOnlyList<RiskFinding> DescribePriceSpikes(
        IEnumerable<PriceSpike> spikes,
        IReadOnlyDictionary<Guid, RiskInvoice> invoices,
        decimal thresholdPct) =>
        spikes
            .Where(spike => invoices.ContainsKey(spike.Point.InvoiceId))
            .Select(spike => BuildPriceFinding(spike, invoices[spike.Point.InvoiceId], thresholdPct))
            .ToList();

    public static IReadOnlyList<RiskFinding> FindFrequentCorrections(IEnumerable<RiskInvoice> invoices, RiskSettings settings)
    {
        var findings = new List<RiskFinding>();
        foreach (var vendor in GroupByVendor(invoices))
        {
            var corrected = vendor
                .Where(invoice => invoice.LifecycleStatus is LifecycleStatus.REPLACED or LifecycleStatus.ADJUSTED)
                .ToList();
            var ratio = Ratio(corrected.Count, vendor.Count);
            if (ratio > settings.ReplacedAdjustedRatioThresholdPct)
            {
                findings.Add(new RiskFinding(
                    RiskRule.ANOMALY_VENDOR_BEHAVIOR,
                    RiskSeverity.MEDIUM,
                    $"{corrected.Count}/{vendor.Count} hóa đơn của người bán trong kỳ ({RiskFormat.Percent(ratio)}) đã bị thay thế hoặc điều chỉnh, vượt ngưỡng {RiskFormat.Percent(settings.ReplacedAdjustedRatioThresholdPct)}.",
                    corrected,
                    VendorMetrics(corrected.Count, vendor.Count, ratio, settings.ReplacedAdjustedRatioThresholdPct),
                    Array.Empty<LegalBasis>())
                {
                    Variant = "REPLACED_ADJUSTED"
                });
            }
        }

        return findings;
    }

    public static IReadOnlyList<RiskFinding> FindOffHoursSigning(IEnumerable<RiskInvoice> invoices, RiskSettings settings)
    {
        var findings = new List<RiskFinding>();
        foreach (var vendor in GroupByVendor(invoices.Where(invoice => invoice.SigningTime.HasValue)))
        {
            var offHours = vendor.Where(invoice => IsOffHours(invoice.SigningTime!.Value, settings)).ToList();
            var ratio = Ratio(offHours.Count, vendor.Count);
            if (ratio > settings.OffHoursRatioThresholdPct)
            {
                findings.Add(new RiskFinding(
                    RiskRule.ANOMALY_VENDOR_BEHAVIOR,
                    RiskSeverity.INFO,
                    $"{offHours.Count}/{vendor.Count} hóa đơn của người bán ({RiskFormat.Percent(ratio)}) được ký ngoài giờ {settings.OfficeHoursStart:HH\\:mm}–{settings.OfficeHoursEnd:HH\\:mm} hoặc vào ngày nghỉ. Bán lẻ và ăn uống thường bán vào các khung giờ này.",
                    offHours,
                    VendorMetrics(offHours.Count, vendor.Count, ratio, settings.OffHoursRatioThresholdPct),
                    Array.Empty<LegalBasis>())
                {
                    Variant = "OFF_HOURS"
                });
            }
        }

        return findings;
    }

    public static IReadOnlyList<RiskFinding> FindNumberGaps(IEnumerable<NumberedInvoice> invoices) =>
        invoices
            .Select(entry => (Entry: entry, Number: ParseNumber(entry.Invoice.InvoiceNumber)))
            .Where(item => item.Number.HasValue)
            .GroupBy(item => (
                item.Entry.Invoice.Direction,
                Seller: TaxCodeNormalizer.Normalize(item.Entry.Invoice.SellerTaxCode) ?? item.Entry.Invoice.SellerTaxCode.Trim(),
                Template: item.Entry.Invoice.TemplateCode.Trim().ToUpperInvariant(),
                Serial: item.Entry.Invoice.SerialCode.Trim().ToUpperInvariant(),
                item.Entry.Invoice.IssueDate.Year))
            .SelectMany(series => FindSeriesGaps(series
                .GroupBy(item => item.Number!.Value)
                .OrderBy(group => group.Key)
                .Select(group => (Number: group.Key, Entry: group.Select(item => item.Entry).MinBy(entry => entry.State)!))
                .ToList()))
            .ToList();

    private static IEnumerable<RiskFinding> FindSeriesGaps(IReadOnlyList<(int Number, NumberedInvoice Entry)> numbers)
    {
        var bounded = numbers
            .SkipWhile(item => item.Entry.State != NumberState.PRESENT)
            .Reverse()
            .SkipWhile(item => item.Entry.State != NumberState.PRESENT)
            .Reverse()
            .ToList();
        var missing = new List<NumberRange>();
        RiskInvoice? beforeFirstGap = null;
        RiskInvoice? afterLastGap = null;
        for (var i = 1; i < bounded.Count; i++)
        {
            if (bounded[i].Number - bounded[i - 1].Number > 1)
            {
                missing.Add(new NumberRange(bounded[i - 1].Number + 1, bounded[i].Number - 1));
                beforeFirstGap ??= bounded[i - 1].Entry.Invoice;
                afterLastGap = bounded[i].Entry.Invoice;
            }
        }

        if (missing.Count > 0)
        {
            yield return BuildGapFinding(
                NumberState.MISSING,
                missing,
                new[] { beforeFirstGap!, afterLastGap! },
                $"{RiskFormat.Count(missing.Sum(range => range.Count))} số chưa có trong hệ thống, giữa số {bounded[0].Number:D8} và {bounded[^1].Number:D8} của ký hiệu {SerialLabel(bounded[0].Entry.Invoice)}. Có thể chỉ là chưa tải lên.");
        }

        foreach (var (state, label) in new[] { (NumberState.INVALID, "không hợp lệ"), (NumberState.SOFT_DELETED, "đã xóa mềm") })
        {
            var excluded = bounded.Where(item => item.Entry.State == state).ToList();
            if (excluded.Count > 0)
            {
                yield return BuildGapFinding(
                    state,
                    MergeRanges(excluded.Select(item => item.Number)),
                    excluded.Select(item => item.Entry.Invoice).ToList(),
                    $"{RiskFormat.Count(excluded.Count)} số của ký hiệu {SerialLabel(bounded[0].Entry.Invoice)} có trong hệ thống nhưng {label}.");
            }
        }
    }

    private static RiskFinding BuildGapFinding(
        NumberState state,
        IReadOnlyList<NumberRange> ranges,
        IReadOnlyList<RiskInvoice> invoices,
        string message) =>
        new(
            RiskRule.ANOMALY_NUMBER_GAP,
            RiskSeverity.INFO,
            message,
            invoices,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["numberState"] = state.ToString(),
                ["numberCount"] = RiskFormat.Number(ranges.Sum(range => range.Count)),
                ["year"] = RiskFormat.Number(invoices[0].IssueDate.Year)
            },
            LegalBasisCatalog.Resolve(RiskRule.ANOMALY_NUMBER_GAP, invoices[0].IssueDate)
                .Union(LegalBasisCatalog.Resolve(RiskRule.ANOMALY_NUMBER_GAP, invoices[^1].IssueDate))
                .ToArray())
        {
            Variant = state.ToString(),
            NumberRanges = ranges
        };

    private static RiskFinding BuildPriceFinding(PriceSpike spike, RiskInvoice invoice, decimal thresholdPct)
    {
        var isIncrease = spike.ChangePercent > 0m;
        var unit = string.IsNullOrWhiteSpace(spike.Point.Unit) ? string.Empty : $" ({spike.Point.Unit.Trim()})";
        return new RiskFinding(
            RiskRule.ANOMALY_PRICE_SPIKE,
            isIncrease ? RiskSeverity.MEDIUM : RiskSeverity.INFO,
            $"Đơn giá \"{spike.Point.ItemName.Trim()}\"{unit} là {RiskFormat.Money(spike.Point.UnitPriceVnd)}, {(isIncrease ? "tăng" : "giảm")} {RiskFormat.Percent(Math.Abs(spike.ChangePercent))} so với trung vị {RiskFormat.Money(spike.MedianPriceVnd)} của {spike.PriorInvoiceCount} hóa đơn trước đó cùng người bán.",
            new[] { invoice },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["unitPriceVnd"] = RiskFormat.Number(spike.Point.UnitPriceVnd),
                ["medianPriceVnd"] = RiskFormat.Number(spike.MedianPriceVnd),
                ["changePercent"] = RiskFormat.Number(spike.ChangePercent),
                ["thresholdPct"] = RiskFormat.Number(thresholdPct),
                ["priorInvoiceCount"] = RiskFormat.Number(spike.PriorInvoiceCount)
            },
            Array.Empty<LegalBasis>())
        {
            Variant = $"LINE_{spike.Point.LineNo}"
        };
    }

    private static IEnumerable<IReadOnlyList<RiskInvoice>> GroupByVendor(IEnumerable<RiskInvoice> invoices) =>
        invoices
            .Where(invoice => invoice.Direction == InvoiceDirection.INPUT)
            .GroupBy(invoice => TaxCodeNormalizer.Normalize(invoice.SellerTaxCode))
            .Where(group => group.Key is not null)
            .Select(group => (IReadOnlyList<RiskInvoice>)group.ToList())
            .Where(group => group.Count >= MinimumVendorInvoices);

    private static Dictionary<string, string> VendorMetrics(int matched, int total, decimal ratio, decimal threshold) =>
        new(StringComparer.Ordinal)
        {
            ["matchedInvoiceCount"] = RiskFormat.Number(matched),
            ["invoiceCount"] = RiskFormat.Number(total),
            ["ratioPct"] = RiskFormat.Number(ratio),
            ["thresholdPct"] = RiskFormat.Number(threshold)
        };

    private static decimal Ratio(int matched, int total) => Math.Round(matched * 100m / total, 2, MidpointRounding.AwayFromZero);

    private static bool IsOffHours(DateTimeOffset signingTime, RiskSettings settings)
    {
        var local = signingTime.ToOffset(VietnamOffset).DateTime;
        var time = TimeOnly.FromDateTime(local);
        return time < settings.OfficeHoursStart ||
               time > settings.OfficeHoursEnd ||
               !WorkingDayCalendar.IsWorkingDay(DateOnly.FromDateTime(local), settings.WorkingWeek, settings.PublicHolidays);
    }

    private static int? ParseNumber(string invoiceNumber)
    {
        var digits = invoiceNumber.Trim();
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit))
        {
            return null;
        }

        digits = digits.TrimStart('0');
        return digits.Length is 0 or > MaxInvoiceNumberDigits
            ? null
            : int.Parse(digits, CultureInfo.InvariantCulture);
    }

    private static IReadOnlyList<NumberRange> MergeRanges(IEnumerable<int> sortedNumbers)
    {
        var ranges = new List<NumberRange>();
        foreach (var number in sortedNumbers)
        {
            if (ranges.Count > 0 && ranges[^1].To == number - 1)
            {
                ranges[^1] = ranges[^1] with { To = number };
            }
            else
            {
                ranges.Add(new NumberRange(number, number));
            }
        }

        return ranges;
    }

    private static string SerialLabel(RiskInvoice invoice) => $"{invoice.TemplateCode}{invoice.SerialCode}";
}
