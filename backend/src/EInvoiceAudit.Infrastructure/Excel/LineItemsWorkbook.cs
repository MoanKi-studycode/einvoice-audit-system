using ClosedXML.Excel;
using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Infrastructure.Excel;

public static class LineItemsWorkbook
{
    public const string SheetName = "ChiTietDongHang";
    public const int ItemNameColumn = 13;
    public const int LineTotalVndColumn = 23;
    public const int VatVndColumn = 24;

    private const string QuantityFormat = "#,##0.######";
    private const string AmountFormat = "#,##0.##";
    private const string RateFormat = "#,##0.####";

    public static readonly string[] Headers =
    {
        "Chiều", "Ký hiệu", "Số hóa đơn", "Ngày lập", "Tên đối tác", "MST đối tác", "Trạng thái hậu kiểm",
        "Chứng từ thanh toán", "Mẫu số", "Loại tiền", "STT dòng", "Tính chất", "Tên hàng hóa, dịch vụ", "Mã hàng",
        "Đơn vị tính", "Số lượng", "Đơn giá", "Chiết khấu dòng", "Thành tiền", "Thuế suất", "Tiền thuế", "Tỷ giá",
        "Thành tiền (VND)", "Tiền thuế (VND)", "Ghi chú"
    };

    public static byte[] Generate(LineItemsReportData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(SheetName);
        for (var col = 0; col < Headers.Length; col++)
        {
            var cell = sheet.Cell(1, col + 1);
            cell.Value = Headers[col];
            cell.Style.Font.Bold = true;
        }

        var row = 2;
        foreach (var item in data.Rows)
        {
            ExcelText.Write(sheet.Cell(row, 1), item.Direction);
            ExcelText.Write(sheet.Cell(row, 2), item.SerialCode);
            ExcelText.Write(sheet.Cell(row, 3), item.InvoiceNumber);
            ExcelText.Write(sheet.Cell(row, 4), item.IssueDate);
            ExcelText.Write(sheet.Cell(row, 5), item.PartnerName);
            ExcelText.Write(sheet.Cell(row, 6), item.PartnerTaxCode);
            ExcelText.Write(sheet.Cell(row, 7), item.AuditStatus);
            ExcelText.Write(sheet.Cell(row, 8), item.PaymentConfirmation);
            ExcelText.Write(sheet.Cell(row, 9), item.TemplateCode);
            ExcelText.Write(sheet.Cell(row, 10), item.CurrencyCode);
            if (item.LineNo is { } lineNo)
            {
                sheet.Cell(row, 11).SetValue(lineNo);
            }

            ExcelText.Write(sheet.Cell(row, 12), item.Nature);
            ExcelText.Write(sheet.Cell(row, ItemNameColumn), item.ItemName);
            ExcelText.Write(sheet.Cell(row, 14), item.ItemCode);
            ExcelText.Write(sheet.Cell(row, 15), item.Unit);
            ExcelText.Write(sheet.Cell(row, 16), item.Quantity, QuantityFormat);
            ExcelText.Write(sheet.Cell(row, 17), item.UnitPrice, AmountFormat);
            ExcelText.Write(sheet.Cell(row, 18), item.DiscountAmount, AmountFormat);
            ExcelText.Write(sheet.Cell(row, 19), item.LineTotal, AmountFormat);
            ExcelText.Write(sheet.Cell(row, 20), item.VatRate);
            ExcelText.Write(sheet.Cell(row, 21), item.VatAmount, AmountFormat);
            ExcelText.Write(sheet.Cell(row, 22), item.ExchangeRate, RateFormat);
            ExcelText.Write(sheet.Cell(row, LineTotalVndColumn), item.LineTotalVnd, ExcelText.MoneyFormat);
            ExcelText.Write(sheet.Cell(row, VatVndColumn), item.VatVnd, ExcelText.MoneyFormat);
            ExcelText.Write(sheet.Cell(row, 25), item.Note);
            row++;
        }

        sheet.Columns(1, Headers.Length).AdjustToContents();
        sheet.SheetView.FreezeRows(1);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }
}
