using ClosedXML.Excel;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Infrastructure.Excel;

/// <summary>
/// Generates standard Vietnamese accounting invoice statements (<c>.xlsx</c>) using ClosedXML.
/// All monetary columns use exact <see cref="decimal"/> values.
/// </summary>
public sealed class ClosedXmlReportService : IExcelReportGenerator
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public byte[] GenerateInvoiceStatement(ExcelReportData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("BangKeHoaDon");

        // Title block
        var directionLabel = data.Direction switch
        {
            "INPUT" => "HÓA ĐƠN ĐẦU VÀO",
            "OUTPUT" => "HÓA ĐƠN ĐẦU RA",
            _ => "TẤT CẢ HÓA ĐƠN (ĐẦU VÀO & ĐẦU RA)"
        };

        sheet.Cell(1, 1).Value = $"BẢNG KÊ {directionLabel}";
        sheet.Range(1, 1, 1, 17).Merge();
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 14;
        sheet.Cell(1, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        sheet.Cell(2, 1).Value = $"Đơn vị: {data.CompanyName} — MST: {data.CompanyTaxCode}";
        sheet.Range(2, 1, 2, 17).Merge();
        sheet.Cell(2, 1).Style.Font.Bold = true;

        var generatedLocal = data.GeneratedAtUtc.ToOffset(VietnamOffset);
        var verifiedNote = data.OnlyVerified ? "Chỉ hóa đơn đã xác thực (VERIFIED)" : "Bao gồm mọi trạng thái kiểm toán";
        sheet.Cell(3, 1).Value =
            $"Kỳ báo cáo: {data.FromDate:dd/MM/yyyy} - {data.ToDate:dd/MM/yyyy} | {verifiedNote} | Xuất lúc: {generatedLocal:dd/MM/yyyy HH:mm:ss} (UTC+7)";
        sheet.Range(3, 1, 3, 17).Merge();
        sheet.Cell(3, 1).Style.Font.Italic = true;

        // Column headers
        const int headerRow = 5;
        string[] headers =
        {
            "STT",
            "Chiều",
            "Mẫu số",
            "Ký hiệu",
            "Số hóa đơn",
            "Ngày lập",
            "MST người bán",
            "Tên người bán",
            "MST người mua",
            "Tên người mua",
            "Mã CQT",
            "Tiền chưa thuế",
            "Chiết khấu",
            "Tiền thuế GTGT",
            "Tổng tiền thanh toán",
            "Vòng đời",
            "Trạng thái kiểm toán"
        };

        for (var col = 0; col < headers.Length; col++)
        {
            var cell = sheet.Cell(headerRow, col + 1);
            cell.Value = headers[col];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E78");
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        }

        // Data rows
        var currentRow = headerRow + 1;
        decimal sumBeforeTax = 0m;
        decimal sumDiscount = 0m;
        decimal sumVat = 0m;
        decimal sumTotal = 0m;

        foreach (var row in data.Rows)
        {
            sheet.Cell(currentRow, 1).Value = row.Index;
            sheet.Cell(currentRow, 2).Value = row.Direction;
            sheet.Cell(currentRow, 3).Value = row.TemplateCode;
            sheet.Cell(currentRow, 4).Value = row.SerialCode;
            sheet.Cell(currentRow, 5).Value = row.InvoiceNumber;
            sheet.Cell(currentRow, 6).Value = row.IssueDate.ToString("dd/MM/yyyy");
            sheet.Cell(currentRow, 7).Value = row.SellerTaxCode;
            sheet.Cell(currentRow, 8).Value = row.SellerName;
            sheet.Cell(currentRow, 9).Value = row.BuyerTaxCode ?? string.Empty;
            sheet.Cell(currentRow, 10).Value = row.BuyerName ?? string.Empty;
            sheet.Cell(currentRow, 11).Value = row.Mccqt ?? string.Empty;
            sheet.Cell(currentRow, 12).Value = row.TotalBeforeTax;
            sheet.Cell(currentRow, 13).Value = row.TotalDiscount;
            sheet.Cell(currentRow, 14).Value = row.TotalVat;
            sheet.Cell(currentRow, 15).Value = row.TotalAmount;
            sheet.Cell(currentRow, 16).Value = row.LifecycleStatus;
            sheet.Cell(currentRow, 17).Value = row.AuditStatus;

            for (var moneyCol = 12; moneyCol <= 15; moneyCol++)
            {
                sheet.Cell(currentRow, moneyCol).Style.NumberFormat.Format = "#,##0";
            }

            for (var col = 1; col <= headers.Length; col++)
            {
                sheet.Cell(currentRow, col).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            }

            sumBeforeTax += row.TotalBeforeTax;
            sumDiscount += row.TotalDiscount;
            sumVat += row.TotalVat;
            sumTotal += row.TotalAmount;
            currentRow++;
        }

        // Summary total row
        sheet.Cell(currentRow, 1).Value = "TỔNG CỘNG";
        sheet.Range(currentRow, 1, currentRow, 11).Merge();
        sheet.Cell(currentRow, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        sheet.Cell(currentRow, 12).Value = sumBeforeTax;
        sheet.Cell(currentRow, 13).Value = sumDiscount;
        sheet.Cell(currentRow, 14).Value = sumVat;
        sheet.Cell(currentRow, 15).Value = sumTotal;

        var totalRange = sheet.Range(currentRow, 1, currentRow, headers.Length);
        totalRange.Style.Font.Bold = true;
        totalRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#D9E1F2");
        totalRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;

        for (var moneyCol = 12; moneyCol <= 15; moneyCol++)
        {
            sheet.Cell(currentRow, moneyCol).Style.NumberFormat.Format = "#,##0";
            sheet.Cell(currentRow, moneyCol).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        }

        sheet.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        return ms.ToArray();
    }
}
