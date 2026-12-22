using ClosedXML.Excel;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Infrastructure.Excel;

public sealed class ClosedXmlReportService : IExcelReportGenerator
{
    public const int CurrencyColumn = 12;
    public const int ExchangeRateColumn = 13;
    public const int OriginalAmountColumn = 14;
    public const int FirstVndColumn = 15;
    public const int LastVndColumn = 18;
    public const string MissingRateLabel = "Thiếu tỷ giá - chưa quy đổi VND";

    private const int LastColumn = 20;
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public byte[] GenerateInvoiceStatement(ExcelReportData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("BangKeHoaDon");

        var directionLabel = data.Direction switch
        {
            "INPUT" => "HÓA ĐƠN ĐẦU VÀO",
            "OUTPUT" => "HÓA ĐƠN ĐẦU RA",
            _ => "TẤT CẢ HÓA ĐƠN (ĐẦU VÀO & ĐẦU RA)"
        };

        sheet.Cell(1, 1).Value = $"BẢNG KÊ {directionLabel}";
        sheet.Range(1, 1, 1, LastColumn).Merge();
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 14;
        sheet.Cell(1, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        sheet.Cell(2, 1).Value = $"Đơn vị: {data.CompanyName} — MST: {data.CompanyTaxCode}";
        sheet.Range(2, 1, 2, LastColumn).Merge();
        sheet.Cell(2, 1).Style.Font.Bold = true;

        var generatedLocal = data.GeneratedAtUtc.ToOffset(VietnamOffset);
        var verifiedNote = data.OnlyVerified ? "Chỉ hóa đơn đã xác thực (VERIFIED)" : "Bao gồm mọi trạng thái kiểm toán";
        sheet.Cell(3, 1).Value =
            $"Kỳ báo cáo: {data.FromDate:dd/MM/yyyy} - {data.ToDate:dd/MM/yyyy} | {verifiedNote} | Xuất lúc: {generatedLocal:dd/MM/yyyy HH:mm:ss} (UTC+7)";
        sheet.Range(3, 1, 3, LastColumn).Merge();
        sheet.Cell(3, 1).Style.Font.Italic = true;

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
            "Loại tiền",
            "Tỷ giá",
            "Tổng tiền nguyên tệ",
            "Tiền chưa thuế (VND)",
            "Chiết khấu (VND)",
            "Tiền thuế GTGT (VND)",
            "Tổng tiền thanh toán (VND)",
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

        var currentRow = headerRow + 1;
        decimal sumBeforeTax = 0m;
        decimal sumDiscount = 0m;
        decimal sumVat = 0m;
        decimal sumTotal = 0m;
        var unconvertedCount = 0;
        var invalidCount = 0;

        foreach (var row in data.Rows)
        {
            var isInvalid = row.AuditStatus == nameof(AuditStatus.INVALID);
            invalidCount += isInvalid ? 1 : 0;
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
            sheet.Cell(currentRow, CurrencyColumn).Value = row.CurrencyCode;
            WriteExchangeRate(sheet.Cell(currentRow, ExchangeRateColumn), row.ExchangeRate);
            sheet.Cell(currentRow, OriginalAmountColumn).Value = row.TotalAmountOriginal;
            sheet.Cell(currentRow, OriginalAmountColumn).Style.NumberFormat.Format = "#,##0.##";

            if (row.TotalAmountVnd is { } totalVnd)
            {
                WriteVndAmount(sheet.Cell(currentRow, FirstVndColumn), row.TotalBeforeTaxVnd ?? 0m);
                WriteVndAmount(sheet.Cell(currentRow, FirstVndColumn + 1), row.TotalDiscountVnd ?? 0m);
                WriteVndAmount(sheet.Cell(currentRow, FirstVndColumn + 2), row.TotalVatVnd ?? 0m);
                WriteVndAmount(sheet.Cell(currentRow, LastVndColumn), totalVnd);
                if (!isInvalid)
                {
                    sumBeforeTax += row.TotalBeforeTaxVnd ?? 0m;
                    sumDiscount += row.TotalDiscountVnd ?? 0m;
                    sumVat += row.TotalVatVnd ?? 0m;
                    sumTotal += totalVnd;
                }
            }
            else
            {
                unconvertedCount += isInvalid ? 0 : 1;
                var missingRange = sheet.Range(currentRow, FirstVndColumn, currentRow, LastVndColumn);
                missingRange.Merge();
                missingRange.FirstCell().Value = MissingRateLabel;
                missingRange.Style.Font.FontColor = XLColor.FromHtml("#C00000");
                missingRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#FFF2CC");
                missingRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }

            sheet.Cell(currentRow, LastVndColumn + 1).Value = row.LifecycleStatus;
            sheet.Cell(currentRow, LastVndColumn + 2).Value = row.AuditStatus;

            for (var col = 1; col <= headers.Length; col++)
            {
                sheet.Cell(currentRow, col).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            }

            currentRow++;
        }

        sheet.Cell(currentRow, 1).Value = "TỔNG CỘNG (VND)";
        sheet.Range(currentRow, 1, currentRow, OriginalAmountColumn).Merge();
        sheet.Cell(currentRow, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        WriteVndAmount(sheet.Cell(currentRow, FirstVndColumn), sumBeforeTax);
        WriteVndAmount(sheet.Cell(currentRow, FirstVndColumn + 1), sumDiscount);
        WriteVndAmount(sheet.Cell(currentRow, FirstVndColumn + 2), sumVat);
        WriteVndAmount(sheet.Cell(currentRow, LastVndColumn), sumTotal);

        var totalRange = sheet.Range(currentRow, 1, currentRow, headers.Length);
        totalRange.Style.Font.Bold = true;
        totalRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#D9E1F2");
        totalRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;

        for (var moneyCol = FirstVndColumn; moneyCol <= LastVndColumn; moneyCol++)
        {
            sheet.Cell(currentRow, moneyCol).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        }

        var noteRow = currentRow + 2;
        sheet.Cell(noteRow, 1).Value =
            "Ghi chú: Hóa đơn ngoại tệ được quy đổi sang VND theo tỷ giá (TGia) ghi trên hóa đơn, làm tròn đến đồng; cột \"Tổng tiền nguyên tệ\" giữ nguyên số tiền trên tờ hóa đơn gốc.";
        sheet.Range(noteRow, 1, noteRow, headers.Length).Merge();
        sheet.Cell(noteRow, 1).Style.Font.Italic = true;

        var warningRow = noteRow + 1;
        if (unconvertedCount > 0)
        {
            WriteWarning(
                sheet.Range(warningRow, 1, warningRow, headers.Length),
                $"Cảnh báo: {unconvertedCount} hóa đơn ngoại tệ thiếu tỷ giá hợp lệ (TGia trống hoặc ≤ 0) chưa được cộng vào dòng TỔNG CỘNG. Vui lòng kiểm tra lại tệp XML gốc.");
            warningRow++;
        }

        if (invalidCount > 0)
        {
            WriteWarning(
                sheet.Range(warningRow, 1, warningRow, headers.Length),
                $"Cảnh báo: {invalidCount} hóa đơn không hợp lệ (INVALID) được liệt kê nhưng không cộng vào dòng TỔNG CỘNG.");
        }

        sheet.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        return ms.ToArray();
    }

    public byte[] GenerateVatRateSummary(VatRateSummaryReportData data) => VatRateSummaryWorkbook.Generate(data);

    public byte[] GenerateLineItems(LineItemsReportData data) => LineItemsWorkbook.Generate(data);

    private static void WriteWarning(IXLRange range, string message)
    {
        range.Merge();
        var cell = range.FirstCell();
        cell.Value = message;
        cell.Style.Font.Bold = true;
        cell.Style.Font.FontColor = XLColor.FromHtml("#C00000");
    }

    private static void WriteVndAmount(IXLCell cell, decimal amount)
    {
        cell.Value = amount;
        cell.Style.NumberFormat.Format = "#,##0";
    }

    private static void WriteExchangeRate(IXLCell cell, decimal? exchangeRate)
    {
        if (exchangeRate is { } rate)
        {
            cell.Value = rate;
            cell.Style.NumberFormat.Format = "#,##0.####";
        }
        else
        {
            cell.Value = "Không có";
        }
    }
}
