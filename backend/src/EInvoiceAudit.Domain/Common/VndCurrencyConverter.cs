namespace EInvoiceAudit.Domain.Common;

public static class VndCurrencyConverter
{
    public const string DomesticCurrencyCode = "VND";

    private static readonly string[] DomesticAliases = { "VND", "VNĐ", "Đ", "ĐỒNG" };

    public static string NormalizeCurrencyCode(string? currencyCode)
    {
        if (string.IsNullOrWhiteSpace(currencyCode))
        {
            return DomesticCurrencyCode;
        }

        var normalized = currencyCode.Trim().ToUpperInvariant();
        return DomesticAliases.Contains(normalized, StringComparer.Ordinal) ? DomesticCurrencyCode : normalized;
    }

    public static bool IsDomestic(string? currencyCode) =>
        NormalizeCurrencyCode(currencyCode) == DomesticCurrencyCode;

    public static decimal? ResolveEffectiveRate(string? currencyCode, decimal? declaredRate)
    {
        if (IsDomestic(currencyCode))
        {
            return 1m;
        }

        return declaredRate is > 0m ? declaredRate : null;
    }

    public static decimal? ResolveStoredRate(string? currencyCode, decimal? declaredRate)
    {
        if (IsDomestic(currencyCode))
        {
            return declaredRate is > 0m ? declaredRate : 1m;
        }

        return declaredRate;
    }

    public static decimal? ToVnd(decimal amount, string? currencyCode, decimal? declaredRate)
    {
        if (IsDomestic(currencyCode))
        {
            return amount;
        }

        if (ResolveEffectiveRate(currencyCode, declaredRate) is not { } rate)
        {
            return null;
        }

        if (rate > 1m && Math.Abs(amount) > NumericLimits.MaxAmount / rate)
        {
            throw NumericLimits.OutOfRange("the total converted to VND");
        }

        return Math.Round(amount * rate, 0, MidpointRounding.AwayFromZero);
    }
}
