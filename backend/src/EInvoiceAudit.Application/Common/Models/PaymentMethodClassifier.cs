using System.Text.RegularExpressions;
using EInvoiceAudit.Application.Common.Text;

namespace EInvoiceAudit.Application.Common.Models;

public enum PaymentMethodKind
{
    UNKNOWN,
    CASH,
    NON_CASH,
    MIXED
}

public static partial class PaymentMethodClassifier
{
    [GeneratedRegex(@"[/,;+&|\-]|\b(?:hoac|va)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeparatorRegex();

    [GeneratedRegex(@"\bKHONG\b.*\bTIEN MAT\b", RegexOptions.CultureInvariant)]
    private static partial Regex CashlessPhraseRegex();

    [GeneratedRegex(@"\b(?:TM|TIEN MAT)\b", RegexOptions.CultureInvariant)]
    private static partial Regex CashRegex();

    [GeneratedRegex(@"^THE$|\b(?:CK|CHUYEN KHOAN|THE (?:TIN DUNG|GHI NO|NGAN HANG|ATM)|(?:QUET|BANG|QUA) THE|ATM|VI DIEN TU|QR|VISA|MASTERCARD|NAPAS|UY NHIEM CHI|UNC|NGAN HANG)\b", RegexOptions.CultureInvariant)]
    private static partial Regex NonCashRegex();

    [GeneratedRegex(@"\b(?:TMCK|CKTM)\b", RegexOptions.CultureInvariant)]
    private static partial Regex MixedRegex();

    public static PaymentMethodKind Classify(string? declared)
    {
        var kinds = SeparatorRegex()
            .Split(VietnameseTextNormalizer.RemoveDiacritics(declared))
            .Select(VietnameseTextNormalizer.NormalizeName)
            .Where(part => part.Length > 0)
            .Select(ClassifyPart)
            .Distinct()
            .ToList();

        return kinds.Count switch
        {
            0 => PaymentMethodKind.UNKNOWN,
            1 => kinds[0],
            _ when kinds.Contains(PaymentMethodKind.CASH) || kinds.Contains(PaymentMethodKind.MIXED) => PaymentMethodKind.MIXED,
            _ => PaymentMethodKind.UNKNOWN
        };
    }

    private static PaymentMethodKind ClassifyPart(string part)
    {
        if (CashlessPhraseRegex().IsMatch(part))
        {
            return PaymentMethodKind.NON_CASH;
        }

        var cash = CashRegex().IsMatch(part);
        var nonCash = NonCashRegex().IsMatch(part);
        if (MixedRegex().IsMatch(part) || (cash && nonCash))
        {
            return PaymentMethodKind.MIXED;
        }

        return cash ? PaymentMethodKind.CASH : nonCash ? PaymentMethodKind.NON_CASH : PaymentMethodKind.UNKNOWN;
    }
}
