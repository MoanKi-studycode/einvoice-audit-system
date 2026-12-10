using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.ValueObjects;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public sealed partial class MathRuleEngine : IMathRuleEngine
{
    private const int NatureGoods = 1;
    private const int NaturePromotion = 2;
    private const int NatureDiscount = 3;
    private const int NatureNote = 4;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*%", RegexOptions.CultureInvariant)]
    private static partial Regex VatRateRegex();

    public MathRuleResult Evaluate(ParsedInvoice invoice, MathRuleContext context)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        ArgumentNullException.ThrowIfNull(context);

        var tolerance = Math.Max(0m, context.RoundingTolerance);
        var violations = new List<string>();
        var warnings = new List<string>();
        var notes = new List<string>();

        decimal goodsSum = 0m;
        decimal discountLinesSum = 0m;
        decimal itemVatSum = 0m;
        var anyItemVat = false;
        var vatLineCount = 0;
        var rateBuckets = new Dictionary<string, VatRateBucket>(StringComparer.Ordinal);
        var unratedTaxableLines = 0;

        foreach (var item in invoice.Items)
        {
            switch (item.Nature)
            {
                case NatureNote:
                    continue;
                case NatureDiscount:
                    EvaluateDiscountLine(item, tolerance, violations, ref discountLinesSum, ref itemVatSum, ref anyItemVat, ref vatLineCount);
                    AccumulateRateBucket(
                        rateBuckets,
                        item.VatRate,
                        -Math.Abs(item.LineTotal ?? 0m),
                        -Math.Abs(item.VatAmount ?? 0m),
                        ref unratedTaxableLines);
                    continue;
            }

            var lineTotal = item.LineTotal ?? 0m;
            goodsSum += lineTotal;
            AccumulateRateBucket(rateBuckets, item.VatRate, lineTotal, item.VatAmount ?? 0m, ref unratedTaxableLines);

            if (item.Nature is NatureGoods or NaturePromotion &&
                item.Quantity is { } quantity &&
                item.UnitPrice is { } unitPrice &&
                item.LineTotal is { } declaredLineTotal &&
                !(item.Nature == NaturePromotion && declaredLineTotal == 0m))
            {
                var discount = item.DiscountAmount ?? 0m;
                var expected = quantity * unitPrice - discount;
                if (Math.Abs(expected - declaredLineTotal) > tolerance)
                {
                    violations.Add(string.Create(CultureInfo.InvariantCulture,
                        $"LINE_{item.LineNo}_AMOUNT_MISMATCH: {quantity:0.######} x {unitPrice:0.##} - {discount:0.##} = {expected:0.##} != {declaredLineTotal:0.##}"));
                }
            }

            if (item.VatAmount is { } vatAmount)
            {
                anyItemVat = true;
                vatLineCount++;
                itemVatSum += vatAmount;

                if (TryParseVatRate(item.VatRate, out var rate) && item.LineTotal is { } baseAmount)
                {
                    var expectedVat = baseAmount * rate;
                    if (Math.Abs(expectedVat - vatAmount) > tolerance)
                    {
                        violations.Add(string.Create(CultureInfo.InvariantCulture,
                            $"LINE_{item.LineNo}_VAT_MISMATCH: {baseAmount:0.##} x {item.VatRate} = {expectedVat:0.##} != {vatAmount:0.##}"));
                    }
                }
            }
        }

        var totals = invoice.Totals;
        var totalDiscount = (totals.TotalDiscount is null || totals.TotalDiscount == 0m) && discountLinesSum > 0m
            ? discountLinesSum
            : totals.TotalDiscount ?? 0m;
        var totalVat = totals.TotalVat ?? (anyItemVat ? itemVatSum : 0m);

        var aggregateVatTolerance = AggregateRoundingTolerance(tolerance, vatLineCount);
        if (anyItemVat && totals.TotalVat is { } declaredVat && Math.Abs(itemVatSum - declaredVat) > aggregateVatTolerance)
        {
            violations.Add(string.Create(CultureInfo.InvariantCulture,
                $"VAT_TOTAL_MISMATCH: sum(line VAT) {itemVatSum:0.##} != TgTThue {declaredVat:0.##}"));
        }

        var vatRateSummaryStatus = EvaluateVatRateSummaries(
            totals,
            rateBuckets,
            unratedTaxableLines,
            discountLinesSum,
            tolerance,
            violations,
            notes);

        if (totals.TotalBeforeTax is { } declaredBeforeTax &&
            Math.Abs(goodsSum - declaredBeforeTax) > tolerance &&
            Math.Abs(goodsSum - totalDiscount - declaredBeforeTax) > tolerance)
        {
            violations.Add(string.Create(CultureInfo.InvariantCulture,
                $"SUBTOTAL_MISMATCH: sum(line totals) {goodsSum:0.##} (discount {totalDiscount:0.##}) != TgTCThue {declaredBeforeTax:0.##}"));
        }

        var computedTotal = goodsSum - totalDiscount + totalVat;
        if (totals.TotalAmount is { } declaredTotal)
        {
            if (Math.Abs(computedTotal - declaredTotal) > tolerance)
            {
                violations.Add(string.Create(CultureInfo.InvariantCulture,
                    $"TOTAL_AMOUNT_MISMATCH: {goodsSum:0.##} - {totalDiscount:0.##} + {totalVat:0.##} = {computedTotal:0.##} != TgTTTBSo {declaredTotal:0.##}"));
            }
        }
        else
        {
            warnings.Add("TOTAL_AMOUNT_MISSING: <TgTTTBSo> not present");
        }

        EvaluateExchangeRate(invoice, warnings);
        EvaluateBuyerTaxCode(invoice, context, warnings, notes);
        EvaluateSellerTaxCode(invoice, context, warnings, notes);
        var directive = BuildRelatedInvoiceDirective(invoice, notes);

        var details = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["computedTotal"] = computedTotal.ToString("0.##", CultureInfo.InvariantCulture),
            ["declaredTotal"] = totals.TotalAmount?.ToString("0.##", CultureInfo.InvariantCulture),
            ["sumLineTotals"] = goodsSum.ToString("0.##", CultureInfo.InvariantCulture),
            ["totalDiscount"] = totalDiscount.ToString("0.##", CultureInfo.InvariantCulture),
            ["totalVat"] = totalVat.ToString("0.##", CultureInfo.InvariantCulture),
            ["roundingTolerance"] = tolerance.ToString("0.##", CultureInfo.InvariantCulture),
            ["vatRateSummary"] = vatRateSummaryStatus,
            ["currencyCode"] = VndCurrencyConverter.NormalizeCurrencyCode(invoice.CurrencyCode),
            ["exchangeRate"] = invoice.ExchangeRate?.ToString("0.####", CultureInfo.InvariantCulture),
            ["totalAmountVnd"] = totals.TotalAmount is { } original
                ? VndCurrencyConverter.ToVnd(original, invoice.CurrencyCode, invoice.ExchangeRate)?.ToString("0.##", CultureInfo.InvariantCulture)
                : null
        };

        if (violations.Count > 0)
        {
            details["errorCode"] = "MATH_DISCREPANCY";
            details["violations"] = string.Join("; ", violations);
            if (warnings.Count > 0)
            {
                details["warnings"] = string.Join("; ", warnings);
            }

            return new MathRuleResult(
                AuditCheckResult.Fail(AuditCheckCode.MATH,
                    $"Accounting math discrepancy detected ({violations.Count} issue(s)): {violations[0]}",
                    details),
                directive,
                notes);
        }

        if (warnings.Count > 0)
        {
            details["errorCode"] = warnings[0].Split(':')[0];
            details["warnings"] = string.Join("; ", warnings);
            return new MathRuleResult(
                AuditCheckResult.Warning(AuditCheckCode.MATH, $"Math rules passed with warnings: {warnings[0]}", details),
                directive,
                notes);
        }

        return new MathRuleResult(
            AuditCheckResult.Pass(AuditCheckCode.MATH, "Line items, VAT and invoice totals are arithmetically consistent.", details),
            directive,
            notes);
    }

    public static bool TryParseVatRate(string? vatRate, out decimal rate)
    {
        rate = 0m;
        if (string.IsNullOrWhiteSpace(vatRate))
        {
            return false;
        }

        var match = VatRateRegex().Match(vatRate);
        if (!match.Success)
        {
            return false;
        }

        var numeric = match.Groups[1].Value.Replace(',', '.');
        if (!decimal.TryParse(numeric, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent))
        {
            return false;
        }

        rate = percent / 100m;
        return true;
    }

    private static void EvaluateDiscountLine(
        ParsedInvoiceItem item,
        decimal tolerance,
        List<string> violations,
        ref decimal discountLinesSum,
        ref decimal itemVatSum,
        ref bool anyItemVat,
        ref int vatLineCount)
    {
        var discountBase = Math.Abs(item.LineTotal ?? 0m);
        discountLinesSum += discountBase;

        if (item.VatAmount is not { } declaredDiscountVat)
        {
            return;
        }

        var discountVat = Math.Abs(declaredDiscountVat);
        anyItemVat = true;
        vatLineCount++;
        itemVatSum -= discountVat;

        if (item.LineTotal.HasValue && TryParseVatRate(item.VatRate, out var rate))
        {
            var expectedVat = discountBase * rate;
            if (Math.Abs(expectedVat - discountVat) > tolerance)
            {
                violations.Add(string.Create(CultureInfo.InvariantCulture,
                    $"LINE_{item.LineNo}_VAT_MISMATCH: {discountBase:0.##} x {item.VatRate} = {expectedVat:0.##} != {discountVat:0.##}"));
            }
        }
    }

    private static void AccumulateRateBucket(
        Dictionary<string, VatRateBucket> buckets,
        string? vatRate,
        decimal taxableAmount,
        decimal vatAmount,
        ref int unratedTaxableLines)
    {
        var key = NormalizeVatRateKey(vatRate);
        if (key is null)
        {
            if (taxableAmount != 0m || vatAmount != 0m)
            {
                unratedTaxableLines++;
            }

            return;
        }

        var bucket = buckets.TryGetValue(key, out var existing) ? existing : new VatRateBucket(0m, 0m, 0);
        buckets[key] = new VatRateBucket(bucket.TaxableAmount + taxableAmount, bucket.VatAmount + vatAmount, bucket.LineCount + 1);
    }

    private static string EvaluateVatRateSummaries(
        ParsedTotals totals,
        Dictionary<string, VatRateBucket> lineBuckets,
        int unratedTaxableLines,
        decimal discountLinesSum,
        decimal tolerance,
        List<string> violations,
        List<string> notes)
    {
        var summaries = totals.VatRateSummaries;
        if (summaries is null || summaries.Count == 0)
        {
            return "NOT_PRESENT";
        }

        if (unratedTaxableLines > 0)
        {
            notes.Add($"VAT_RATE_SUMMARY_SKIPPED: {unratedTaxableLines} line(s) without TSuat");
            return "SKIPPED";
        }

        var declaredBuckets = new Dictionary<string, (decimal Taxable, decimal? Vat)>(StringComparer.Ordinal);
        foreach (var summary in summaries)
        {
            var key = NormalizeVatRateKey(summary.VatRate);
            if (key is null)
            {
                notes.Add("VAT_RATE_SUMMARY_ENTRY_WITHOUT_RATE");
                continue;
            }

            var current = declaredBuckets.TryGetValue(key, out var found) ? found : (Taxable: 0m, Vat: (decimal?)0m);
            declaredBuckets[key] = (
                current.Taxable + (summary.TaxableAmount ?? 0m),
                summary.VatAmount is { } vat && current.Vat is { } runningVat ? runningVat + vat : null);
        }

        var invoiceLevelDiscount = discountLinesSum == 0m ? totals.TotalDiscount ?? 0m : 0m;
        var isSingleRate = lineBuckets.Count <= 1 && declaredBuckets.Count <= 1;
        var violationCountBefore = violations.Count;

        foreach (var key in lineBuckets.Keys.Union(declaredBuckets.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            var lines = lineBuckets.TryGetValue(key, out var lineBucket) ? lineBucket : new VatRateBucket(0m, 0m, 0);
            var declared = declaredBuckets.TryGetValue(key, out var declaredBucket) ? declaredBucket : (Taxable: 0m, Vat: (decimal?)0m);

            var netOfInvoiceDiscountAllowed = isSingleRate && invoiceLevelDiscount > 0m;
            var netTaxable = lines.TaxableAmount - invoiceLevelDiscount;
            var taxableMatches =
                Math.Abs(lines.TaxableAmount - declared.Taxable) <= tolerance ||
                (netOfInvoiceDiscountAllowed && Math.Abs(netTaxable - declared.Taxable) <= tolerance);

            var vatTolerance = AggregateRoundingTolerance(tolerance, lines.LineCount);
            var vatMatches = declared.Vat is not { } declaredVat ||
                Math.Abs(lines.VatAmount - declaredVat) <= vatTolerance ||
                (netOfInvoiceDiscountAllowed &&
                 TryParseVatRate(key, out var summaryRate) &&
                 Math.Abs(netTaxable * summaryRate - declaredVat) <= vatTolerance);

            if (!taxableMatches || !vatMatches)
            {
                violations.Add(string.Create(CultureInfo.InvariantCulture,
                    $"VAT_RATE_SUMMARY_MISMATCH: TSuat {key} lines ThTien {lines.TaxableAmount:0.##} / TThue {lines.VatAmount:0.##} != LTSuat ThTien {declared.Taxable:0.##} / TThue {declared.Vat?.ToString("0.##", CultureInfo.InvariantCulture) ?? "-"}"));
            }
        }

        return violations.Count == violationCountBefore ? "MATCHED" : "MISMATCHED";
    }

    private static decimal AggregateRoundingTolerance(decimal tolerance, int roundedLineCount) =>
        Math.Max(tolerance, Math.Ceiling(roundedLineCount * 0.5m));

    public static string? NormalizeVatRateKey(string? vatRate)
    {
        if (string.IsNullOrWhiteSpace(vatRate))
        {
            return null;
        }

        if (TryParseVatRate(vatRate, out var rate))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{rate * 100m:0.##}%");
        }

        return vatRate.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
    }

    private readonly record struct VatRateBucket(decimal TaxableAmount, decimal VatAmount, int LineCount);

    private static void EvaluateExchangeRate(ParsedInvoice invoice, List<string> warnings)
    {
        var currencyCode = VndCurrencyConverter.NormalizeCurrencyCode(invoice.CurrencyCode);
        if (VndCurrencyConverter.ResolveEffectiveRate(currencyCode, invoice.ExchangeRate) is not null)
        {
            return;
        }

        var declared = invoice.ExchangeRate?.ToString("0.####", CultureInfo.InvariantCulture) ?? "missing";
        warnings.Add($"EXCHANGE_RATE_MISSING: DVTTe {currencyCode} requires TGia > 0 (TGia={declared}); totals are excluded from VND summaries");
    }

    private static void EvaluateBuyerTaxCode(ParsedInvoice invoice, MathRuleContext context, List<string> warnings, List<string> notes)
    {
        if (context.Direction != InvoiceDirection.INPUT)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(context.CompanyTaxCode) && string.IsNullOrWhiteSpace(context.CompanyLegacyTaxCode))
        {
            notes.Add("BUYER_TAX_CODE_CHECK_SKIPPED: company tax code not configured");
            return;
        }

        var buyerTaxCode = invoice.Buyer.TaxCode;
        if (string.IsNullOrWhiteSpace(buyerTaxCode))
        {
            warnings.Add("BUYER_TAX_CODE_MISSING: INPUT invoice has no buyer tax code");
            return;
        }

        var matches =
            TaxCodeNormalizer.AreEquivalent(buyerTaxCode, context.CompanyTaxCode) ||
            TaxCodeNormalizer.AreEquivalent(buyerTaxCode, context.CompanyLegacyTaxCode);

        if (!matches)
        {
            warnings.Add($"BUYER_TAX_CODE_MISMATCH: buyer {buyerTaxCode} is not the company tax code {context.CompanyTaxCode}");
        }
    }

    private static void EvaluateSellerTaxCode(ParsedInvoice invoice, MathRuleContext context, List<string> warnings, List<string> notes)
    {
        if (context.Direction != InvoiceDirection.OUTPUT)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(context.CompanyTaxCode) && string.IsNullOrWhiteSpace(context.CompanyLegacyTaxCode))
        {
            notes.Add("SELLER_TAX_CODE_CHECK_SKIPPED: company tax code not configured");
            return;
        }

        var sellerTaxCode = invoice.Seller.TaxCode;
        if (string.IsNullOrWhiteSpace(sellerTaxCode))
        {
            warnings.Add("SELLER_TAX_CODE_MISSING: OUTPUT invoice has no seller tax code");
            return;
        }

        var matches =
            TaxCodeNormalizer.AreEquivalent(sellerTaxCode, context.CompanyTaxCode) ||
            TaxCodeNormalizer.AreEquivalent(sellerTaxCode, context.CompanyLegacyTaxCode);

        if (!matches)
        {
            warnings.Add($"SELLER_TAX_CODE_MISMATCH: seller {sellerTaxCode} is not the company tax code {context.CompanyTaxCode}");
        }
    }

    private static RelatedInvoiceDirective? BuildRelatedInvoiceDirective(ParsedInvoice invoice, List<string> notes)
    {
        var related = invoice.RelatedInvoice;
        if (related is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(related.TemplateCode) ||
            string.IsNullOrWhiteSpace(related.SerialCode) ||
            string.IsNullOrWhiteSpace(related.InvoiceNumber) ||
            string.IsNullOrWhiteSpace(invoice.Seller.TaxCode))
        {
            notes.Add("RELATED_INVOICE_REFERENCE_INCOMPLETE");
            return null;
        }

        LifecycleStatus? target = related.IsReplacement
            ? LifecycleStatus.REPLACED
            : related.IsAdjustment ? LifecycleStatus.ADJUSTED : null;

        if (target is null)
        {
            notes.Add($"RELATED_INVOICE_NATURE_UNKNOWN: TCHDon={related.Nature}");
            return null;
        }

        var originalKey = new InvoiceKey(invoice.Seller.TaxCode, related.TemplateCode, related.SerialCode, related.InvoiceNumber);
        var refJson = JsonSerializer.Serialize(new
        {
            nature = related.Nature,
            kind = related.IsReplacement ? "REPLACEMENT" : "ADJUSTMENT",
            relatedInvoiceType = related.RelatedInvoiceType,
            templateCode = related.TemplateCode,
            serialCode = related.SerialCode,
            invoiceNumber = related.InvoiceNumber,
            issueDate = related.IssueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            note = related.Note
        }, JsonOptions);

        notes.Add($"RELATED_INVOICE_{(related.IsReplacement ? "REPLACEMENT" : "ADJUSTMENT")}: {originalKey.ToCompositeKey()}");
        return new RelatedInvoiceDirective(originalKey, target.Value, related.IsReplacement, refJson);
    }
}
