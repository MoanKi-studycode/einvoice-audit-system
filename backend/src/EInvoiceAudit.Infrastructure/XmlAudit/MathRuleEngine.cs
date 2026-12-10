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

        foreach (var item in invoice.Items)
        {
            switch (item.Nature)
            {
                case NatureNote:
                    continue;
                case NatureDiscount:
                    discountLinesSum += Math.Abs(item.LineTotal ?? 0m);
                    continue;
            }

            var lineTotal = item.LineTotal ?? 0m;
            goodsSum += lineTotal;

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

        if (anyItemVat && totals.TotalVat is { } declaredVat && Math.Abs(itemVatSum - declaredVat) > tolerance)
        {
            violations.Add(string.Create(CultureInfo.InvariantCulture,
                $"VAT_TOTAL_MISMATCH: sum(line VAT) {itemVatSum:0.##} != TgTThue {declaredVat:0.##}"));
        }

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
