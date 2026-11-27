using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Exceptions;

namespace EInvoiceAudit.Infrastructure.Excel;

/// <summary>
/// Parses General Department of Taxation (hoadondientu.gdt.gov.vn) Excel statements using ClosedXML
/// by flexibly matching normalized Vietnamese/English column headers.
/// </summary>
public sealed partial class GdtExcelParser : IGdtExcelParser
{
    private const int MaxHeaderScanRows = 25;

    private static readonly string[] DateFormats =
    {
        "dd/MM/yyyy",
        "d/M/yyyy",
        "yyyy-MM-dd",
        "dd-MM-yyyy",
        "dd/MM/yyyy HH:mm:ss",
        "yyyy-MM-dd HH:mm:ss"
    };

    [GeneratedRegex(@"^([1-6])([CK]\d{2}[A-Z0-9]{3})$", RegexOptions.CultureInvariant)]
    private static partial Regex Circular78CombinedSerialRegex();

    public IReadOnlyList<GdtInvoiceRecord> Parse(Stream excelStream)
    {
        ArgumentNullException.ThrowIfNull(excelStream);

        XLWorkbook workbook;
        try
        {
            workbook = new XLWorkbook(excelStream);
        }
        catch (Exception ex)
        {
            throw new DomainException("INVALID_GDT_EXCEL", $"Unable to read Excel workbook: {ex.Message}", 400, innerException: ex);
        }

        using (workbook)
        {
            var worksheet = workbook.Worksheets.FirstOrDefault()
                ?? throw new DomainException("INVALID_GDT_EXCEL", "Excel workbook does not contain any worksheet.", 400);

            var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 0;
            var lastCol = worksheet.LastColumnUsed()?.ColumnNumber() ?? 0;
            if (lastRow == 0 || lastCol == 0)
            {
                throw new DomainException("INVALID_GDT_EXCEL", "Excel worksheet is empty.", 400);
            }

            var (headerRowNumber, columns) = LocateHeaderRow(worksheet, Math.Min(lastRow, MaxHeaderScanRows), lastCol);
            if (headerRowNumber < 0 || !columns.HasMinimumRequiredColumns)
            {
                throw new DomainException(
                    "INVALID_GDT_EXCEL_HEADERS",
                    "Could not locate required GDT columns (Seller Tax Code, Serial Code, Invoice Number) in the Excel sheet.",
                    400);
            }

            var records = new List<GdtInvoiceRecord>();
            for (var r = headerRowNumber + 1; r <= lastRow; r++)
            {
                var row = worksheet.Row(r);
                if (row.IsEmpty())
                {
                    continue;
                }

                var rawSellerTax = ReadString(row, columns.SellerTaxCodeCol);
                var rawNumber = ReadString(row, columns.InvoiceNumberCol);
                var rawSerial = ReadString(row, columns.SerialCodeCol);

                // Skip footer/summary rows (e.g., "Tổng cộng") or blank lines
                if (string.IsNullOrWhiteSpace(rawSellerTax) && string.IsNullOrWhiteSpace(rawNumber))
                {
                    continue;
                }

                var sellerTaxCode = TaxCodeNormalizer.Normalize(rawSellerTax);
                if (sellerTaxCode is null || string.IsNullOrWhiteSpace(rawNumber) || string.IsNullOrWhiteSpace(rawSerial))
                {
                    continue;
                }

                var templateCode = ReadString(row, columns.TemplateCodeCol)?.Trim().ToUpperInvariant() ?? string.Empty;
                var serialCode = rawSerial.Trim().ToUpperInvariant();

                // Split combined Circular 78 serial like "2C26MYY" if TemplateCode column is absent
                var combinedMatch = Circular78CombinedSerialRegex().Match(serialCode);
                if (combinedMatch.Success)
                {
                    if (string.IsNullOrEmpty(templateCode))
                    {
                        templateCode = combinedMatch.Groups[1].Value;
                    }

                    serialCode = combinedMatch.Groups[2].Value;
                }

                if (string.IsNullOrEmpty(templateCode))
                {
                    templateCode = "1";
                }

                var issueDate = ReadDate(row, columns.IssueDateCol);
                var totalBeforeTax = ReadDecimal(row, columns.TotalBeforeTaxCol);
                var totalVat = ReadDecimal(row, columns.TotalVatCol);
                var totalAmount = ReadDecimal(row, columns.TotalAmountCol);
                if (totalAmount == 0m && (totalBeforeTax != 0m || totalVat != 0m))
                {
                    totalAmount = totalBeforeTax + totalVat;
                }

                records.Add(new GdtInvoiceRecord(
                    SellerTaxCode: sellerTaxCode,
                    SellerName: ReadString(row, columns.SellerNameCol)?.Trim(),
                    TemplateCode: templateCode,
                    SerialCode: serialCode,
                    InvoiceNumber: rawNumber.Trim(),
                    IssueDate: issueDate,
                    TotalBeforeTax: totalBeforeTax,
                    TotalVat: totalVat,
                    TotalAmount: totalAmount,
                    InvoiceStatus: ReadString(row, columns.StatusCol)?.Trim(),
                    Mccqt: ReadString(row, columns.MccqtCol)?.Trim()));
            }

            return records;
        }
    }

    private static (int HeaderRow, ColumnMap Map) LocateHeaderRow(IXLWorksheet sheet, int maxRow, int maxCol)
    {
        var bestRow = -1;
        var bestScore = 0;
        var bestMap = new ColumnMap();

        for (var r = 1; r <= maxRow; r++)
        {
            var map = new ColumnMap();
            for (var c = 1; c <= maxCol; c++)
            {
                var raw = sheet.Cell(r, c).GetFormattedString();
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                var header = VietnameseTextNormalizer.NormalizeName(raw);
                AssignColumn(map, header, c);
            }

            var score = map.MatchedColumnCount;
            if (map.HasMinimumRequiredColumns && score > bestScore)
            {
                bestRow = r;
                bestScore = score;
                bestMap = map;
            }
        }

        return (bestRow, bestMap);
    }

    private static void AssignColumn(ColumnMap map, string header, int col)
    {
        if (map.TemplateCodeCol == 0 && (header.Contains("MAU SO") || header == "KHMSHDON" || header.Contains("TEMPLATE")))
        {
            map.TemplateCodeCol = col;
            return;
        }

        if (map.SerialCodeCol == 0 && (header.Contains("KY HIEU") || header == "KHHDON" || header.Contains("SERIAL")))
        {
            map.SerialCodeCol = col;
            return;
        }

        if (map.InvoiceNumberCol == 0 && (header.Contains("SO HOA DON") || header == "SO HD" || header == "SHDON" || header.Contains("INVOICE NUMBER")))
        {
            map.InvoiceNumberCol = col;
            return;
        }

        if (map.IssueDateCol == 0 && (header.Contains("NGAY LAP") || header.Contains("NGAY HOA DON") || header == "NLAP" || header.Contains("ISSUE DATE")))
        {
            map.IssueDateCol = col;
            return;
        }

        if (map.SellerTaxCodeCol == 0 &&
            ((header.Contains("MST") || header.Contains("MA SO THUE") || header.Contains("TAX CODE")) &&
             !header.Contains("NGUOI MUA") && !header.Contains("BUYER")))
        {
            map.SellerTaxCodeCol = col;
            return;
        }

        if (map.SellerNameCol == 0 &&
            (header.Contains("TEN NGUOI BAN") || header == "NGUOI BAN" || header.Contains("DON VI BAN") || header.Contains("SELLER NAME")))
        {
            map.SellerNameCol = col;
            return;
        }

        if (map.TotalBeforeTaxCol == 0 &&
            (header.Contains("CHUA THUE") || header.Contains("TIEN HANG") || header.Contains("BEFORE TAX")))
        {
            map.TotalBeforeTaxCol = col;
            return;
        }

        if (map.TotalVatCol == 0 &&
            ((header.Contains("TIEN THUE") || header.Contains("THUE GTGT") || header.Contains("VAT")) && !header.Contains("CHUA THUE") && !header.Contains("MA SO THUE")))
        {
            map.TotalVatCol = col;
            return;
        }

        if (map.TotalAmountCol == 0 &&
            (header.Contains("TONG TIEN THANH TOAN") || header.Contains("TONG CONG TIEN THANH TOAN") || header.Contains("TONG THANH TOAN") || header == "TONG TIEN" || header.Contains("TOTAL AMOUNT")))
        {
            map.TotalAmountCol = col;
            return;
        }

        if (map.StatusCol == 0 && (header.Contains("TRANG THAI") || header.Contains("STATUS")))
        {
            map.StatusCol = col;
            return;
        }

        if (map.MccqtCol == 0 && (header.Contains("MA CQT") || header.Contains("MA CUA CQT") || header == "MCCQT"))
        {
            map.MccqtCol = col;
        }
    }

    private static string? ReadString(IXLRow row, int col)
    {
        if (col <= 0)
        {
            return null;
        }

        var cell = row.Cell(col);
        if (cell.IsEmpty())
        {
            return null;
        }

        var text = cell.GetFormattedString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static DateOnly? ReadDate(IXLRow row, int col)
    {
        if (col <= 0)
        {
            return null;
        }

        var cell = row.Cell(col);
        if (cell.IsEmpty())
        {
            return null;
        }

        if (cell.DataType == XLDataType.DateTime && cell.TryGetValue(out DateTime dt))
        {
            return DateOnly.FromDateTime(dt);
        }

        var raw = cell.GetFormattedString()?.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (DateTime.TryParseExact(raw, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
        {
            return DateOnly.FromDateTime(exact);
        }

        return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var loose)
            ? DateOnly.FromDateTime(loose)
            : null;
    }

    private static decimal ReadDecimal(IXLRow row, int col)
    {
        if (col <= 0)
        {
            return 0m;
        }

        var cell = row.Cell(col);
        if (cell.IsEmpty())
        {
            return 0m;
        }

        if (cell.DataType == XLDataType.Number && cell.TryGetValue(out decimal numeric))
        {
            return numeric;
        }

        var raw = cell.GetFormattedString()?.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 0m;
        }

        return Pdf.PdfPigInvoiceExtractor.ParseVietnameseAmount(raw) ?? 0m;
    }

    private sealed class ColumnMap
    {
        public int TemplateCodeCol { get; set; }
        public int SerialCodeCol { get; set; }
        public int InvoiceNumberCol { get; set; }
        public int IssueDateCol { get; set; }
        public int SellerTaxCodeCol { get; set; }
        public int SellerNameCol { get; set; }
        public int TotalBeforeTaxCol { get; set; }
        public int TotalVatCol { get; set; }
        public int TotalAmountCol { get; set; }
        public int StatusCol { get; set; }
        public int MccqtCol { get; set; }

        public bool HasMinimumRequiredColumns =>
            SellerTaxCodeCol > 0 && SerialCodeCol > 0 && InvoiceNumberCol > 0;

        public int MatchedColumnCount =>
            (TemplateCodeCol > 0 ? 1 : 0) +
            (SerialCodeCol > 0 ? 1 : 0) +
            (InvoiceNumberCol > 0 ? 1 : 0) +
            (IssueDateCol > 0 ? 1 : 0) +
            (SellerTaxCodeCol > 0 ? 1 : 0) +
            (SellerNameCol > 0 ? 1 : 0) +
            (TotalBeforeTaxCol > 0 ? 1 : 0) +
            (TotalVatCol > 0 ? 1 : 0) +
            (TotalAmountCol > 0 ? 1 : 0) +
            (StatusCol > 0 ? 1 : 0) +
            (MccqtCol > 0 ? 1 : 0);
    }
}
