using System.Globalization;
using System.Text;

namespace EInvoiceAudit.Application.Common.Text;

public static class VietnameseTextNormalizer
{
    // Ordered longest-first so the most specific prefix is stripped.
    private static readonly string[] LegalPrefixes =
    {
        "HO KINH DOANH CA THE",
        "HO KINH DOANH",
        "HKD",
        "CONG TY TNHH MOT THANH VIEN",
        "CONG TY TNHH MTV",
        "CONG TY TNHH",
        "CONG TY CO PHAN",
        "CONG TY CP",
        "CONG TY",
        "DOANH NGHIEP TU NHAN",
        "DNTN"
    };

    public static string RemoveDiacritics(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            builder.Append(ch switch
            {
                'đ' => 'd',
                'Đ' => 'D',
                _ => ch
            });
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Uppercase, diacritic-free, punctuation-free, single-spaced representation.</summary>
    public static string NormalizeName(string? text)
    {
        var plain = RemoveDiacritics(text).ToUpperInvariant();
        var builder = new StringBuilder(plain.Length);
        foreach (var ch in plain)
        {
            builder.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static string StripLegalPrefixes(string normalizedName)
    {
        foreach (var prefix in LegalPrefixes)
        {
            if (normalizedName.StartsWith(prefix + " ", StringComparison.Ordinal))
            {
                return normalizedName[(prefix.Length + 1)..];
            }
        }

        return normalizedName;
    }

    /// <summary>
    /// Case/diacritic-insensitive name comparison. Legal-form prefixes ("HỘ KINH DOANH", "CÔNG TY TNHH"...)
    /// are ignored, and a whole-word containment of at least two words is accepted
    /// (e.g. certificate CN "LẠI THỊ NGỌC LAN" vs seller "HỘ KINH DOANH LẠI THỊ NGỌC LAN").
    /// </summary>
    public static bool NamesMatch(string? first, string? second)
    {
        var a = NormalizeName(first);
        var b = NormalizeName(second);
        if (a.Length == 0 || b.Length == 0)
        {
            return false;
        }

        if (a == b)
        {
            return true;
        }

        var strippedA = StripLegalPrefixes(a);
        var strippedB = StripLegalPrefixes(b);
        if (strippedA == strippedB)
        {
            return true;
        }

        var (shorter, longer) = strippedA.Length <= strippedB.Length
            ? (strippedA, strippedB)
            : (strippedB, strippedA);

        if (shorter.Split(' ').Length < 2)
        {
            return false;
        }

        return (" " + longer + " ").Contains(" " + shorter + " ", StringComparison.Ordinal);
    }
}
