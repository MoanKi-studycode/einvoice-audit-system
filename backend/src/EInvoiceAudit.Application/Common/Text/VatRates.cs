using System.Globalization;
using System.Text.RegularExpressions;

namespace EInvoiceAudit.Application.Common.Text;

public static partial class VatRates
{
    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*%", RegexOptions.CultureInvariant)]
    private static partial Regex RateRegex();

    public static bool TryParse(string? vatRate, out decimal rate)
    {
        rate = 0m;
        if (string.IsNullOrWhiteSpace(vatRate))
        {
            return false;
        }

        var match = RateRegex().Match(vatRate);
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

    public static string? NormalizeKey(string? vatRate)
    {
        if (string.IsNullOrWhiteSpace(vatRate))
        {
            return null;
        }

        if (TryParse(vatRate, out var rate))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{rate * 100m:0.##}%");
        }

        return vatRate.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
    }
}
