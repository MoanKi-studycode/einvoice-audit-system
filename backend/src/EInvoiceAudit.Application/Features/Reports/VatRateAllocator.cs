using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Domain.Common;

namespace EInvoiceAudit.Application.Features.Reports;

public enum VatRateGroup
{
    KCT,
    RATE_0,
    RATE_5,
    RATE_8,
    RATE_10,
    KKKNT,
    OTHER,
    UNCLASSIFIED
}

public enum InvoiceLineSource
{
    DATABASE,
    ORIGINAL_XML,
    NONE,
    UNREADABLE
}

public enum VatRateAllocationIssue
{
    NONE,
    NOT_CONVERTED,
    NO_LINES,
    XML_UNREADABLE,
    UNRATED_LINE,
    TOTALS_MISMATCH
}

public sealed record ExportInvoiceLine(
    int LineNo,
    int? Nature,
    string? ItemCode,
    string ItemName,
    string? Unit,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountAmount,
    decimal LineTotal,
    string? VatRate,
    decimal VatAmount)
{
    public bool IsNote => Nature == InvoiceLineNature.Note;

    public decimal SignedLineTotal => Nature == InvoiceLineNature.Discount ? -Math.Abs(LineTotal) : LineTotal;

    public decimal SignedVatAmount => Nature == InvoiceLineNature.Discount ? -Math.Abs(VatAmount) : VatAmount;
}

public sealed record VatRateAllocationInput(
    string CurrencyCode,
    decimal? ExchangeRate,
    decimal TotalBeforeTax,
    decimal TotalVat,
    decimal? TotalBeforeTaxVnd,
    decimal? TotalVatVnd,
    InvoiceLineSource Source,
    IReadOnlyList<ExportInvoiceLine> Lines);

public sealed record VatRateShare(VatRateGroup Group, string RateLabel, decimal TaxableVnd, decimal VatVnd);

public sealed record VatRateAllocation(IReadOnlyList<VatRateShare> Shares, VatRateAllocationIssue Issue);

public static class VatRateAllocator
{
    public const string UnclassifiedLabel = "Chưa phân loại";

    public static VatRateAllocation Allocate(VatRateAllocationInput input, decimal tolerance)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.TotalBeforeTaxVnd is not { } taxableVnd || input.TotalVatVnd is not { } vatVnd)
        {
            return new VatRateAllocation(Array.Empty<VatRateShare>(), VatRateAllocationIssue.NOT_CONVERTED);
        }

        VatRateAllocation Unclassified(VatRateAllocationIssue issue) =>
            new(new[] { new VatRateShare(VatRateGroup.UNCLASSIFIED, UnclassifiedLabel, taxableVnd, vatVnd) }, issue);

        switch (input.Source)
        {
            case InvoiceLineSource.NONE:
                return Unclassified(VatRateAllocationIssue.NO_LINES);
            case InvoiceLineSource.UNREADABLE:
                return Unclassified(VatRateAllocationIssue.XML_UNREADABLE);
        }

        var buckets = new List<(string Key, decimal Taxable, decimal Vat)>();
        var ratedLines = 0;
        foreach (var line in input.Lines.Where(l => !l.IsNote))
        {
            var key = VatRates.NormalizeKey(line.VatRate);
            if (key is null)
            {
                if (line.LineTotal != 0m || line.VatAmount != 0m)
                {
                    return Unclassified(VatRateAllocationIssue.UNRATED_LINE);
                }

                continue;
            }

            ratedLines++;
            var index = buckets.FindIndex(b => b.Key == key);
            if (index < 0)
            {
                buckets.Add((key, line.SignedLineTotal, line.SignedVatAmount));
            }
            else
            {
                buckets[index] = (key, buckets[index].Taxable + line.SignedLineTotal, buckets[index].Vat + line.SignedVatAmount);
            }
        }

        if (buckets.Count == 0)
        {
            return Unclassified(VatRateAllocationIssue.NO_LINES);
        }

        if (buckets.Count == 1)
        {
            return new VatRateAllocation(new[] { Share(buckets[0].Key, taxableVnd, vatVnd) }, VatRateAllocationIssue.NONE);
        }

        var shares = new List<VatRateShare>();
        foreach (var bucket in buckets)
        {
            if (VndCurrencyConverter.ToVnd(bucket.Taxable, input.CurrencyCode, input.ExchangeRate) is not { } bucketTaxable ||
                VndCurrencyConverter.ToVnd(bucket.Vat, input.CurrencyCode, input.ExchangeRate) is not { } bucketVat)
            {
                return new VatRateAllocation(Array.Empty<VatRateShare>(), VatRateAllocationIssue.NOT_CONVERTED);
            }

            shares.Add(Share(bucket.Key, bucketTaxable, bucketVat));
        }

        var residualTaxable = taxableVnd - shares.Sum(s => s.TaxableVnd);
        var residualVat = vatVnd - shares.Sum(s => s.VatVnd);
        var vatTolerance = Math.Max(tolerance, Math.Ceiling(ratedLines * 0.5m));
        var matched =
            Math.Abs(input.TotalBeforeTax - buckets.Sum(b => b.Taxable)) <= tolerance &&
            Math.Abs(input.TotalVat - buckets.Sum(b => b.Vat)) <= vatTolerance;

        if (matched)
        {
            var largest = shares.IndexOf(shares.MaxBy(s => Math.Abs(s.TaxableVnd))!);
            shares[largest] = shares[largest] with
            {
                TaxableVnd = shares[largest].TaxableVnd + residualTaxable,
                VatVnd = shares[largest].VatVnd + residualVat
            };
            return new VatRateAllocation(shares, VatRateAllocationIssue.NONE);
        }

        if (residualTaxable != 0m || residualVat != 0m)
        {
            shares.Add(new VatRateShare(VatRateGroup.UNCLASSIFIED, UnclassifiedLabel, residualTaxable, residualVat));
        }

        return new VatRateAllocation(shares, VatRateAllocationIssue.TOTALS_MISMATCH);
    }

    public static (VatRateGroup Group, string Label) Classify(string? vatRate)
    {
        var key = VatRates.NormalizeKey(vatRate);
        return key switch
        {
            null => (VatRateGroup.UNCLASSIFIED, UnclassifiedLabel),
            "KCT" => (VatRateGroup.KCT, key),
            "KKKNT" => (VatRateGroup.KKKNT, key),
            "0%" => (VatRateGroup.RATE_0, key),
            "5%" => (VatRateGroup.RATE_5, key),
            "8%" => (VatRateGroup.RATE_8, key),
            "10%" => (VatRateGroup.RATE_10, key),
            _ => (VatRateGroup.OTHER, key)
        };
    }

    private static VatRateShare Share(string key, decimal taxableVnd, decimal vatVnd)
    {
        var (group, label) = Classify(key);
        return new VatRateShare(group, label, taxableVnd, vatVnd);
    }
}
