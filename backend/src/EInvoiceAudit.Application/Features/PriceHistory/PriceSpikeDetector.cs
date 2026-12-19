using EInvoiceAudit.Application.Common.Text;

namespace EInvoiceAudit.Application.Features.PriceHistory;

public sealed record PricePoint(
    Guid InvoiceId,
    int LineNo,
    string SellerTaxCode,
    string ItemName,
    string? Unit,
    DateOnly IssueDate,
    decimal UnitPriceVnd);

public sealed record PriceSpike(
    PricePoint Point,
    decimal MedianPriceVnd,
    int PriorInvoiceCount,
    decimal ChangePercent);

public sealed record PriceSpikeResult(
    IReadOnlyList<PriceSpike> Spikes,
    IReadOnlyCollection<Guid> UnstableItemInvoiceIds);

public static class PriceSpikeDetector
{
    public const int MinimumPriorInvoices = 3;

    private const int UnstableShareDivisor = 3;

    public static PriceSpikeResult Detect(IEnumerable<PricePoint> points, DateOnly fromDate, decimal thresholdPct)
    {
        var spikes = new List<PriceSpike>();
        var unstable = new HashSet<Guid>();
        foreach (var series in points.Where(point => point.UnitPriceVnd > 0m).GroupBy(BuildKey).Where(group => group.Key.Item.Length > 0))
        {
            var earlierPrices = new List<decimal>();
            var earlierInvoices = new HashSet<Guid>();
            foreach (var day in series.GroupBy(point => point.IssueDate).OrderBy(group => group.Key))
            {
                if (day.Key >= fromDate && earlierInvoices.Count >= MinimumPriorInvoices)
                {
                    var median = Median(earlierPrices);
                    if (HasStablePrice(earlierPrices, median, thresholdPct))
                    {
                        spikes.AddRange(day
                            .Select(point => new PriceSpike(point, median, earlierInvoices.Count, ChangePercent(point.UnitPriceVnd, median)))
                            .Where(spike => Math.Abs(spike.ChangePercent) > thresholdPct));
                    }
                    else
                    {
                        unstable.UnionWith(day.Select(point => point.InvoiceId));
                    }
                }

                foreach (var point in day)
                {
                    InsertSorted(earlierPrices, point.UnitPriceVnd);
                    earlierInvoices.Add(point.InvoiceId);
                }
            }
        }

        var ordered = spikes
            .OrderByDescending(spike => spike.ChangePercent)
            .ThenByDescending(spike => spike.Point.IssueDate)
            .ThenBy(spike => spike.Point.InvoiceId)
            .ThenBy(spike => spike.Point.LineNo)
            .ToList();
        return new PriceSpikeResult(ordered, unstable);
    }

    private static (string Seller, string Item, string Unit) BuildKey(PricePoint point) =>
        (TaxCodeNormalizer.Normalize(point.SellerTaxCode) ?? point.SellerTaxCode.Trim(),
         VietnameseTextNormalizer.NormalizeName(point.ItemName),
         VietnameseTextNormalizer.NormalizeName(point.Unit));

    private static decimal Median(List<decimal> sortedPrices)
    {
        var middle = sortedPrices.Count / 2;
        return sortedPrices.Count % 2 == 1
            ? sortedPrices[middle]
            : (sortedPrices[middle - 1] + sortedPrices[middle]) / 2m;
    }

    private static bool HasStablePrice(List<decimal> prices, decimal median, decimal thresholdPct) =>
        prices.Count(price => Math.Abs(ChangePercent(price, median)) > thresholdPct) * UnstableShareDivisor <= prices.Count;

    private static decimal ChangePercent(decimal price, decimal median) =>
        Math.Round((price - median) / median * 100m, 2, MidpointRounding.AwayFromZero);

    private static void InsertSorted(List<decimal> sortedPrices, decimal price)
    {
        var index = sortedPrices.BinarySearch(price);
        sortedPrices.Insert(index < 0 ? ~index : index, price);
    }
}
