using System.Text;
using System.Text.RegularExpressions;

namespace EInvoiceAudit.Application.Common.Text;

public static partial class TaxCodeNormalizer
{
    [GeneratedRegex(@"^(\d{10}(-\d{3})?|\d{12})$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidFormatRegex();

    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var builder = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsAsciiDigit(ch) || ch == '-')
            {
                builder.Append(ch);
            }
        }

        var result = builder.ToString().Trim('-');
        return result.Length == 0 ? null : result;
    }

    public static bool IsValidFormat(string? taxCode)
    {
        var normalized = Normalize(taxCode);
        return normalized is not null && ValidFormatRegex().IsMatch(normalized);
    }

    public static string BasePart(string normalized) => normalized.Split('-')[0];

    /// <summary>
    /// Equal tax codes, or same 10-digit parent code for a branch (<c>0100109106-001</c> ≈ <c>0100109106</c>).
    /// </summary>
    public static bool AreEquivalent(string? first, string? second, bool allowBranchMatch = true)
    {
        var a = Normalize(first);
        var b = Normalize(second);
        if (a is null || b is null)
        {
            return false;
        }

        if (string.Equals(a, b, StringComparison.Ordinal))
        {
            return true;
        }

        if (!allowBranchMatch)
        {
            return false;
        }

        var baseA = BasePart(a);
        var baseB = BasePart(b);
        return baseA.Length == 10 && string.Equals(baseA, baseB, StringComparison.Ordinal);
    }

    public static int DigitLength(string? taxCode)
    {
        var normalized = Normalize(taxCode);
        return normalized is null ? 0 : BasePart(normalized).Length;
    }
}
