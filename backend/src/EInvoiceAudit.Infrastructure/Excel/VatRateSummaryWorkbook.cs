using ClosedXML.Excel;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Reports;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Infrastructure.Excel;

public static class VatRateSummaryWorkbook
{
    public const string SalesSheetName = "BanRa";
    public const string PurchasesSheetName = "MuaVao";
    public const string GrandTotalLabel = "TỔNG CỘNG";
    public const int HeaderRow = 6;
    public const int TaxableColumn = 7;
    public const int RateColumn = 8;
    public const int VatColumn = 9;
    public const int NoteColumn = 10;

    private const int LastColumn = 10;
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    private static readonly (VatRateGroup Group, string Title, string Short)[] Groups =
    {
        (VatRateGroup.KCT, "Hàng hóa, dịch vụ không chịu thuế GTGT (KCT)", "KCT"),
        (VatRateGroup.RATE_0, "Hàng hóa, dịch vụ chịu thuế suất 0%", "0%"),
        (VatRateGroup.RATE_5, "Hàng hóa, dịch vụ chịu thuế suất 5%", "5%"),
        (VatRateGroup.RATE_8, "Hàng hóa, dịch vụ chịu thuế suất 8%", "8%"),
        (VatRateGroup.RATE_10, "Hàng hóa, dịch vụ chịu thuế suất 10%", "10%"),
        (VatRateGroup.KKKNT, "Không phải kê khai, tính nộp thuế GTGT (KKKNT)", "KKKNT"),
        (VatRateGroup.OTHER, "Thuế suất khác", "thuế suất khác"),
        (VatRateGroup.UNCLASSIFIED, "Chưa phân loại được thuế suất", "chưa phân loại")
    };

    public static string SubtotalLabel(VatRateGroup group) =>
        "Cộng " + Groups.Single(g => g.Group == group).Short;

    public static byte[] Generate(VatRateSummaryReportData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var workbook = new XLWorkbook();
        foreach (var sheet in data.Sheets)
        {
            WriteSheet(workbook, data, sheet);
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void WriteSheet(XLWorkbook workbook, VatRateSummaryReportData data, VatRateSummarySheet sheetData)
    {
        var isSales = sheetData.Direction == InvoiceDirection.OUTPUT;
        var sheet = workbook.Worksheets.Add(isSales ? SalesSheetName : PurchasesSheetName);
        var partner = isSales ? "người mua" : "người bán";

        Title(sheet, 1, $"BẢNG KÊ ĐỐI CHIẾU NỘI BỘ THEO THUẾ SUẤT - HÓA ĐƠN {(isSales ? "BÁN RA" : "MUA VÀO")}", bold: true, size: 14);
        Title(sheet, 2, $"Đơn vị: {data.CompanyName} - MST: {data.CompanyTaxCode}", bold: true, size: 11);
        var generatedLocal = data.GeneratedAtUtc.ToOffset(VietnamOffset);
        var verifiedNote = data.OnlyVerified ? "Chỉ hóa đơn đã xác thực (VERIFIED)" : "Mọi trạng thái hậu kiểm trừ hóa đơn không hợp lệ";
        Title(sheet, 3, $"Kỳ: {data.FromDate:dd/MM/yyyy} - {data.ToDate:dd/MM/yyyy} | {verifiedNote} | Xuất lúc: {generatedLocal:dd/MM/yyyy HH:mm:ss} (UTC+7)", bold: false, size: 11);
        Title(sheet, 4, "Bảng kê đối chiếu nội bộ, hỗ trợ lập tờ khai 01/GTGT trên HTKK. Không phải phụ lục nộp kèm tờ khai. Hóa đơn nhiều thuế suất được tách thành nhiều dòng.", bold: false, size: 10);

        string[] headers =
        {
            "STT", "Ký hiệu", "Số hóa đơn", "Ngày lập", $"Tên {partner}", $"MST {partner}",
            "Doanh số chưa thuế (VND)", "Thuế suất", "Thuế GTGT (VND)", "Ghi chú"
        };
        for (var col = 0; col < headers.Length; col++)
        {
            var cell = sheet.Cell(HeaderRow, col + 1);
            cell.Value = headers[col];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E78");
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            cell.Style.Alignment.WrapText = true;
        }

        var row = HeaderRow + 1;
        decimal grandTaxable = 0m;
        decimal grandVat = 0m;
        var notConverted = 0;
        var unclassified = 0;
        var index = 0;
        foreach (var (group, title, _) in Groups)
        {
            var rows = sheetData.Rows
                .Where(r => r.Group == group)
                .OrderBy(r => r.IssueDate)
                .ThenBy(r => r.InvoiceNumber, StringComparer.Ordinal)
                .ThenBy(r => r.RateLabel, StringComparer.Ordinal)
                .ToList();
            if (rows.Count == 0 && group is VatRateGroup.OTHER or VatRateGroup.UNCLASSIFIED)
            {
                continue;
            }

            index++;
            var groupCell = sheet.Cell(row, 1);
            groupCell.Value = $"{index}. {title}";
            sheet.Range(row, 1, row, LastColumn).Style.Font.Bold = true;
            sheet.Range(row, 1, row, LastColumn).Style.Fill.BackgroundColor = XLColor.FromHtml("#E2EFDA");
            row++;

            decimal taxable = 0m;
            decimal vat = 0m;
            for (var i = 0; i < rows.Count; i++)
            {
                var item = rows[i];
                sheet.Cell(row, 1).Value = i + 1;
                ExcelText.Write(sheet.Cell(row, 2), item.SerialCode);
                ExcelText.Write(sheet.Cell(row, 3), item.InvoiceNumber);
                ExcelText.Write(sheet.Cell(row, 4), item.IssueDate);
                ExcelText.Write(sheet.Cell(row, 5), item.PartnerName);
                ExcelText.Write(sheet.Cell(row, 6), item.PartnerTaxCode);
                ExcelText.Write(sheet.Cell(row, TaxableColumn), item.TaxableVnd, ExcelText.MoneyFormat);
                ExcelText.Write(sheet.Cell(row, RateColumn), item.RateLabel);
                ExcelText.Write(sheet.Cell(row, VatColumn), item.VatVnd, ExcelText.MoneyFormat);
                ExcelText.Write(sheet.Cell(row, NoteColumn), item.Note);
                if (item.TaxableVnd is { } rowTaxable && item.VatVnd is { } rowVat)
                {
                    taxable += rowTaxable;
                    vat += rowVat;
                }
                else
                {
                    notConverted++;
                }

                unclassified += group == VatRateGroup.UNCLASSIFIED ? 1 : 0;
                row++;
            }

            Total(sheet, row, SubtotalLabel(group), taxable, vat, "#F2F2F2");
            grandTaxable += taxable;
            grandVat += vat;
            row++;
        }

        Total(sheet, row, GrandTotalLabel, grandTaxable, grandVat, "#D9E1F2");
        row += 2;
        if (unclassified > 0)
        {
            Warning(sheet, row++, $"Cảnh báo: {unclassified} dòng chưa phân loại được thuế suất. Kiểm tra XML gốc trước khi kê khai.");
        }

        if (notConverted > 0)
        {
            Warning(sheet, row, $"Cảnh báo: {notConverted} hóa đơn ngoại tệ thiếu tỷ giá chưa được cộng vào tổng.");
        }

        sheet.Columns(1, LastColumn - 1).AdjustToContents();
        sheet.Column(NoteColumn).Width = 60;
        sheet.SheetView.FreezeRows(HeaderRow);
    }

    private static void Title(IXLWorksheet sheet, int row, string text, bool bold, double size)
    {
        var range = sheet.Range(row, 1, row, LastColumn);
        range.Merge();
        var cell = range.FirstCell();
        cell.Value = text;
        cell.Style.Font.Bold = bold;
        cell.Style.Font.FontSize = size;
    }

    private static void Total(IXLWorksheet sheet, int row, string label, decimal taxable, decimal vat, string color)
    {
        sheet.Cell(row, 1).Value = label;
        ExcelText.Write(sheet.Cell(row, TaxableColumn), taxable, ExcelText.MoneyFormat);
        ExcelText.Write(sheet.Cell(row, VatColumn), vat, ExcelText.MoneyFormat);
        var range = sheet.Range(row, 1, row, LastColumn);
        range.Style.Font.Bold = true;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml(color);
    }

    private static void Warning(IXLWorksheet sheet, int row, string message)
    {
        var range = sheet.Range(row, 1, row, LastColumn);
        range.Merge();
        range.FirstCell().Value = message;
        range.Style.Font.Bold = true;
        range.Style.Font.FontColor = XLColor.FromHtml("#C00000");
    }
}
