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

public static class PriceSpikeDetector
{
    public const int MinimumPriorInvoices = 3;

    public static IReadOnlyList<PriceSpike> Detect(IEnumerable<PricePoint> points, DateOnly fromDate, decimal thresholdPct)
    {
        var spikes = new List<PriceSpike>();
        foreach (var series in points.Where(point => point.UnitPriceVnd > 0m).GroupBy(BuildKey).Where(group => group.Key.Item.Length > 0))
        {
            var earlierPrices = new List<decimal>();
            var earlierInvoices = new HashSet<Guid>();
            foreach (var day in series.GroupBy(point => point.IssueDate).OrderBy(group => group.Key))
            {
                if (day.Key >= fromDate && earlierInvoices.Count >= MinimumPriorInvoices)
                {
                    var median = Median(earlierPrices);
                    spikes.AddRange(day
                        .Select(point => new PriceSpike(point, median, earlierInvoices.Count, ChangePercent(point.UnitPriceVnd, median)))
                        .Where(spike => Math.Abs(spike.ChangePercent) > thresholdPct));
                }

                foreach (var point in day)
                {
                    InsertSorted(earlierPrices, point.UnitPriceVnd);
                    earlierInvoices.Add(point.InvoiceId);
                }
            }
        }

        return spikes
            .OrderByDescending(spike => spike.ChangePercent)
            .ThenByDescending(spike => spike.Point.IssueDate)
            .ThenBy(spike => spike.Point.InvoiceId)
            .ThenBy(spike => spike.Point.LineNo)
            .ToList();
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

    private static decimal ChangePercent(decimal price, decimal median) =>
        Math.Round((price - median) / median * 100m, 2, MidpointRounding.AwayFromZero);

    private static void InsertSorted(List<decimal> sortedPrices, decimal price)
    {
        var index = sortedPrices.BinarySearch(price);
        sortedPrices.Insert(index < 0 ? ~index : index, price);
    }
}
