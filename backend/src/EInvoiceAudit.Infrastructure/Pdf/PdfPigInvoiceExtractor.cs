using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace EInvoiceAudit.Infrastructure.Pdf;

/// <summary>
/// Extracts Vietnamese e-invoice metadata from PDF files using <c>UglyToad.PdfPig</c> + Regex.
/// Never throws on scanned / image-only PDFs — returns <c>HasExtractableText = false</c> so the
/// caller routes the record to <c>MANUAL_REVIEW</c> (PRD UC-02 &amp; UC-08).
/// </summary>
public sealed partial class PdfPigInvoiceExtractor : IPdfParser
{
    private readonly ILogger<PdfPigInvoiceExtractor> _logger;

    public PdfPigInvoiceExtractor(ILogger<PdfPigInvoiceExtractor> logger)
    {
        _logger = logger;
    }

    [GeneratedRegex(@"Mã\s*số\s*thuế\s*(?:\([^)]*\))?\s*[:：]\s*(\d{10}(?:-\d{3})?|\d{12})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TaxCodeLabelRegex();

    [GeneratedRegex(@"Mẫu\s*số\s*(?:\([^)]*\))?\s*[:：]\s*([0-9A-Z/.-]{1,15})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TemplateLabelRegex();

    [GeneratedRegex(@"Ký\s*hiệu\s*(?:\([^)]*\))?\s*[:：]\s*([0-9A-Z]{4,12})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SerialLabelRegex();

    [GeneratedRegex(@"^([1-6])([CK]\d{2}[A-Z0-9]{3})$", RegexOptions.CultureInvariant)]
    private static partial Regex Circular78CombinedSerialRegex();

    [GeneratedRegex(@"(?:^|[\r\n\s])Số(?:\s*hóa\s*đơn)?\s*(?:\([^)]*\))?\s*[:：]\s*(\d{1,12})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InvoiceNumberRegex();

    [GeneratedRegex(@"Ngày\s*(\d{1,2})\s*tháng\s*(\d{1,2})\s*năm\s*(\d{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VietnameseDateRegex();

    [GeneratedRegex(@"Mã\s*(?:của\s*)?CQT\s*[:：]\s*([A-Z0-9-]{8,50})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MccqtRegex();

    [GeneratedRegex(@"Mã\s*tra\s*cứu\s*[:：]\s*([A-Z0-9_-]{4,100})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LookupCodeRegex();

    // Ordered from highest-priority invoice grand total to sales-invoice subtotal
    private static readonly Regex[] TotalAmountPatterns =
    {
        new(@"Tổng\s*(?:cộng\s*)?tiền\s*thanh\s*toán\s*(?:\([^)]*\))?\s*[:：]?\s*([\d.,]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant),
        new(@"Tổng\s*thanh\s*toán\s*(?:\([^)]*\))?\s*[:：]?\s*([\d.,]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant),
        new(@"Cộng\s*tiền\s*bán\s*hàng\s*hóa\s*,?\s*dịch\s*vụ\s*(?:\([^)]*\))?\s*[:：]?\s*([\d.,]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant),
        new(@"Cộng\s*tiền\s*hàng\s*(?:\([^)]*\))?\s*[:：]?\s*([\d.,]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant)
    };

    public PdfExtractionResult Extract(byte[] pdfContent)
    {
        if (pdfContent is null || pdfContent.Length == 0)
        {
            return EmptyResult(0, "EMPTY_PDF_CONTENT");
        }

        var notes = new List<string>();
        var rawTextBuilder = new StringBuilder();
        int pageCount;

        try
        {
            using var document = PdfDocument.Open(pdfContent);
            pageCount = document.NumberOfPages;
            foreach (var page in document.GetPages())
            {
                var ordered = ContentOrderTextExtractor.GetText(page);
                if (!string.IsNullOrWhiteSpace(ordered))
                {
                    rawTextBuilder.AppendLine(ordered);
                }
                else if (!string.IsNullOrWhiteSpace(page.Text))
                {
                    rawTextBuilder.AppendLine(page.Text);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PdfPig failed to read PDF content; flagging for MANUAL_REVIEW.");
            return EmptyResult(0, $"PDF_PARSE_ERROR: {ex.Message}");
        }

        var rawText = rawTextBuilder.ToString().Trim();
        if (string.IsNullOrWhiteSpace(rawText))
        {
            notes.Add("SCANNED_OR_IMAGE_ONLY_PDF");
            return EmptyResult(pageCount, notes);
        }

        return ParseFromText(rawText, pageCount, notes);
    }

    public static PdfExtractionResult ParseFromText(string rawText, int pageCount = 1, List<string>? notes = null)
    {
        notes ??= new List<string>();

        if (string.IsNullOrWhiteSpace(rawText))
        {
            notes.Add("SCANNED_OR_IMAGE_ONLY_PDF");
            return EmptyResult(pageCount, notes);
        }

        // First "Mã số thuế:" before footer belongs to the seller
        var sellerTaxCode = ExtractSellerTaxCode(rawText);
        var templateCode = ExtractGroup(TemplateLabelRegex(), rawText)?.ToUpperInvariant();
        var rawSerial = ExtractGroup(SerialLabelRegex(), rawText)?.ToUpperInvariant();
        var serialCode = rawSerial;

        // Circular 78 PDFs often display combined "Ký hiệu: 2C26MYY" (Template "2" + Serial "C26MYY")
        if (rawSerial is not null)
        {
            var combinedMatch = Circular78CombinedSerialRegex().Match(rawSerial);
            if (combinedMatch.Success)
            {
                templateCode ??= combinedMatch.Groups[1].Value;
                serialCode = combinedMatch.Groups[2].Value;
            }
        }

        var invoiceNumber = ExtractGroup(InvoiceNumberRegex(), rawText);
        var issueDate = ExtractVietnameseDate(rawText);
        var totalAmount = ExtractTotalAmount(rawText);
        var mccqt = ExtractGroup(MccqtRegex(), rawText)?.ToUpperInvariant();
        var lookupCode = ExtractGroup(LookupCodeRegex(), rawText);

        if (sellerTaxCode is null)
        {
            notes.Add("PDF_SELLER_TAX_CODE_NOT_FOUND");
        }

        if (serialCode is null || invoiceNumber is null)
        {
            notes.Add("PDF_SERIAL_OR_NUMBER_NOT_FOUND");
        }

        if (totalAmount is null)
        {
            notes.Add("PDF_TOTAL_AMOUNT_NOT_FOUND");
        }

        return new PdfExtractionResult(
            HasExtractableText: true,
            PageCount: pageCount,
            RawText: rawText,
            SellerTaxCode: sellerTaxCode,
            TemplateCode: templateCode,
            SerialCode: serialCode,
            InvoiceNumber: invoiceNumber,
            IssueDate: issueDate,
            TotalAmount: totalAmount,
            Mccqt: mccqt,
            LookupCode: lookupCode,
            Notes: notes);
    }

    /// <summary>
    /// Parses Vietnamese/international monetary strings (e.g., <c>1.300.000</c>, <c>300.000</c>,
    /// <c>1.300.000,50</c>, <c>1,300,000.50</c>) into <see cref="decimal"/>.
    /// </summary>
    public static decimal? ParseVietnameseAmount(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var cleaned = raw.Trim().TrimEnd('.', ',');
        if (cleaned.Length == 0)
        {
            return null;
        }

        var hasDot = cleaned.Contains('.');
        var hasComma = cleaned.Contains(',');

        string normalized;
        if (hasDot && hasComma)
        {
            // Whichever separator appears last is the decimal separator
            var lastDot = cleaned.LastIndexOf('.');
            var lastComma = cleaned.LastIndexOf(',');
            normalized = lastComma > lastDot
                ? cleaned.Replace(".", string.Empty).Replace(',', '.')
                : cleaned.Replace(",", string.Empty);
        }
        else if (hasDot)
        {
            var parts = cleaned.Split('.');
            var isThousandsGrouped = parts.Length > 2 || (parts.Length == 2 && parts[1].Length == 3);
            normalized = isThousandsGrouped ? cleaned.Replace(".", string.Empty) : cleaned;
        }
        else if (hasComma)
        {
            var parts = cleaned.Split(',');
            var isThousandsGrouped = parts.Length > 2 || (parts.Length == 2 && parts[1].Length == 3);
            normalized = isThousandsGrouped ? cleaned.Replace(",", string.Empty) : cleaned.Replace(',', '.');
        }
        else
        {
            normalized = cleaned;
        }

        return decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static string? ExtractSellerTaxCode(string rawText)
    {
        var match = TaxCodeLabelRegex().Match(rawText);
        return match.Success ? TaxCodeNormalizer.Normalize(match.Groups[1].Value) : null;
    }

    private static DateOnly? ExtractVietnameseDate(string rawText)
    {
        var match = VietnameseDateRegex().Match(rawText);
        if (!match.Success)
        {
            return null;
        }

        if (int.TryParse(match.Groups[1].Value, out var day) &&
            int.TryParse(match.Groups[2].Value, out var month) &&
            int.TryParse(match.Groups[3].Value, out var year))
        {
            try
            {
                return new DateOnly(year, month, day);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        return null;
    }

    private static decimal? ExtractTotalAmount(string rawText)
    {
        foreach (var pattern in TotalAmountPatterns)
        {
            var matches = pattern.Matches(rawText);
            for (var i = matches.Count - 1; i >= 0; i--)
            {
                var parsed = ParseVietnameseAmount(matches[i].Groups[1].Value);
                if (parsed is not null)
                {
                    return parsed;
                }
            }
        }

        return null;
    }

    private static string? ExtractGroup(Regex regex, string input)
    {
        var match = regex.Match(input);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    private static PdfExtractionResult EmptyResult(int pageCount, string note) =>
        EmptyResult(pageCount, new List<string> { note });

    private static PdfExtractionResult EmptyResult(int pageCount, List<string> notes) => new(
        HasExtractableText: false,
        PageCount: pageCount,
        RawText: string.Empty,
        SellerTaxCode: null,
        TemplateCode: null,
        SerialCode: null,
        InvoiceNumber: null,
        IssueDate: null,
        TotalAmount: null,
        Mccqt: null,
        LookupCode: null,
        Notes: notes);
}
