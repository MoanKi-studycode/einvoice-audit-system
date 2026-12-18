using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Domain.Common;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace EInvoiceAudit.Infrastructure.Pdf;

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
        var pageCount = 0;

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
            _logger.LogWarning(ex, "PdfPig failed to read PDF content.");
            return EmptyResult(pageCount, $"PDF_PARSE_ERROR: {ex.Message}") with
            {
                IsUnreadable = pageCount == 0 && ex is not PdfDocumentEncryptedException
            };
        }

        if (pageCount == 0)
        {
            return EmptyResult(0, "PDF_HAS_NO_PAGES") with { IsUnreadable = true };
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

        var sellerTaxCode = ExtractSellerTaxCode(rawText);
        var templateCode = ExtractGroup(TemplateLabelRegex(), rawText)?.ToUpperInvariant();
        var rawSerial = ExtractGroup(SerialLabelRegex(), rawText)?.ToUpperInvariant();
        var serialCode = rawSerial;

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
            Notes: notes,
            Buyer: PdfInvoiceContentReader.ReadBuyer(rawText),
            LineItems: PdfInvoiceContentReader.ReadLineItems(rawText));
    }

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
                if (parsed is { } amount && NumericLimits.IsStorable(amount, NumericLimits.MaxAmount))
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
