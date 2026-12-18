using System.Text.RegularExpressions;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;

namespace EInvoiceAudit.Infrastructure.Pdf;

public static partial class PdfInvoiceContentReader
{
    private const int MaxBuyerBlockLines = 15;
    private const int MaxLinesBetweenBuyerLabels = 4;
    private const int MaxNameLength = 400;

    [GeneratedRegex(@"^Họ\s*(?:và\s*)?tên\s*người\s*mua", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BuyerContactLabelRegex();

    [GeneratedRegex(@"^Tên\s*(?:đơn\s*vị|công\s*ty)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BuyerOrganizationLabelRegex();

    [GeneratedRegex(@"^(?:Mã\s*số\s*thuế|MST)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TaxCodeLabelRegex();

    [GeneratedRegex(@"^(?:Hình\s*thức\s*thanh\s*toán|HÓA\s*ĐƠN|STT)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BuyerBlockEndRegex();

    [GeneratedRegex(@"\d{10}(?:-\d{3})?(?!\d)|\d{12}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex TaxCodeRegex();

    [GeneratedRegex(@"Số\s*lượng\s+Đơn\s*giá\s+Thành\s*tiền$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ItemTableHeaderRegex();

    [GeneratedRegex(@"^(?:Cộng|Tổng|Số\s*tiền\s*viết)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ItemTableEndRegex();

    public static PdfBuyerBlock? ReadBuyer(string rawText)
    {
        var lines = SplitLines(rawText);
        var contactIndex = Array.FindIndex(lines, line => BuyerContactLabelRegex().IsMatch(line));
        if (contactIndex < 0)
        {
            return null;
        }

        var names = new List<string>();
        string? taxCode = null;
        var readingName = false;
        var start = FindBuyerBlockStart(lines, contactIndex);
        var end = Math.Min(lines.Length, start + MaxBuyerBlockLines);

        for (var i = start; i < end && !BuyerBlockEndRegex().IsMatch(lines[i]); i++)
        {
            var line = lines[i];
            var separator = line.IndexOfAny([':', '：']);
            if (separator < 0)
            {
                if (readingName && names.Count > 0)
                {
                    names[^1] = Shorten($"{names[^1]} {line}");
                }

                continue;
            }

            var value = line[(separator + 1)..].Trim();
            readingName = BuyerContactLabelRegex().IsMatch(line) || BuyerOrganizationLabelRegex().IsMatch(line);
            if (readingName)
            {
                names.Add(Shorten(value));
            }
            else if (taxCode is null && TaxCodeLabelRegex().IsMatch(line))
            {
                var match = TaxCodeRegex().Match(value);
                taxCode = match.Success ? match.Value : Shorten(value);
            }
        }

        return new PdfBuyerBlock(taxCode, names.Where(name => name.Length > 0).ToList());
    }

    public static IReadOnlyList<PdfLineItem>? ReadLineItems(string rawText)
    {
        var lines = SplitLines(rawText);
        var headerIndex = Array.FindIndex(lines, line => ItemTableHeaderRegex().IsMatch(line));
        if (headerIndex < 0)
        {
            return null;
        }

        var items = new List<PdfLineItem>();
        for (var i = headerIndex + 1; i < lines.Length && !ItemTableEndRegex().IsMatch(lines[i]); i++)
        {
            if (TryReadLineItem(lines[i]) is { } item)
            {
                items.Add(item);
            }
        }

        return items;
    }

    private static PdfLineItem? TryReadLineItem(string line)
    {
        var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var isColumnNumberRow = tokens.Length > 4 && !line.Any(char.IsLetter);
        if (tokens.Length < 3 || isColumnNumberRow)
        {
            return null;
        }

        return ParseQuantity(tokens[^3]) is { } quantity &&
               ParseSigned(tokens[^2]) is { } unitPrice &&
               ParseSigned(tokens[^1]) is { } lineTotal
            ? new PdfLineItem(quantity, unitPrice, lineTotal)
            : null;
    }

    private static decimal? ParseQuantity(string token) =>
        ParseSigned(token.Contains('.') || token.Count(c => c == ',') != 1 ? token : token.Replace(',', '.') + "0000");

    private static decimal? ParseSigned(string token)
    {
        var negative = token.StartsWith('-');
        var amount = PdfPigInvoiceExtractor.ParseVietnameseAmount(negative ? token[1..] : token);
        return negative ? -amount : amount;
    }

    private static int FindBuyerBlockStart(string[] lines, int contactIndex)
    {
        for (var i = contactIndex - 1; i >= Math.Max(0, contactIndex - MaxLinesBetweenBuyerLabels); i--)
        {
            if (TaxCodeLabelRegex().IsMatch(lines[i]))
            {
                break;
            }

            if (BuyerOrganizationLabelRegex().IsMatch(lines[i]))
            {
                return i;
            }
        }

        return contactIndex;
    }

    private static string[] SplitLines(string rawText) =>
        rawText.Normalize().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string Shorten(string value) => value.Length <= MaxNameLength ? value : value[..MaxNameLength];
}
