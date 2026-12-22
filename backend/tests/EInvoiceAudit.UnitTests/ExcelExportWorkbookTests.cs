using ClosedXML.Excel;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Reports;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Excel;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class ExcelExportWorkbookTests
{
    private static readonly DateOnly IssueDate = new(2026, 11, 15);

    [Fact]
    public void Vat_Rate_Summary_Should_Group_Rows_With_Subtotals_And_Keep_Text_Cells()
    {
        var rows = new[]
        {
            Row(VatRateGroup.RATE_10, "10%", "00000001", 900_000m, 90_000m),
            Row(VatRateGroup.RATE_8, "8%", "00000001", 500_000m, 40_000m),
            Row(VatRateGroup.RATE_10, "10%", "00000002", 100_000m, 10_000m),
            Row(VatRateGroup.UNCLASSIFIED, VatRateAllocator.UnclassifiedLabel, "00000003", null, null)
        };
        var data = new VatRateSummaryReportData("Công ty hư cấu", "0105555555", IssueDate, IssueDate, false, DateTimeOffset.UnixEpoch,
            new[] { new VatRateSummarySheet(InvoiceDirection.INPUT, rows) });

        using var workbook = new XLWorkbook(new MemoryStream(new ClosedXmlReportService().GenerateVatRateSummary(data)));
        var sheet = workbook.Worksheet(VatRateSummaryWorkbook.PurchasesSheetName);

        workbook.Worksheets.Should().ContainSingle();
        sheet.Cell(1, 1).GetString().Should().Contain("MUA VÀO");
        sheet.Cell(4, 1).GetString().Should().Contain("hỗ trợ lập tờ khai 01/GTGT trên HTKK").And.Contain("Không phải phụ lục nộp");
        sheet.Cell(VatRateSummaryWorkbook.HeaderRow, 6).GetString().Should().Be("MST người bán");
        var subtotal10 = sheet.RowsUsed().Single(r => r.Cell(1).GetString() == VatRateSummaryWorkbook.SubtotalLabel(VatRateGroup.RATE_10));
        subtotal10.Cell(VatRateSummaryWorkbook.TaxableColumn).GetValue<decimal>().Should().Be(1_000_000m);
        subtotal10.Cell(VatRateSummaryWorkbook.VatColumn).GetValue<decimal>().Should().Be(100_000m);
        sheet.RowsUsed().Should().Contain(r => r.Cell(1).GetString() == "Cộng KCT");
        sheet.RowsUsed().Should().NotContain(r => r.Cell(1).GetString() == "Cộng thuế suất khác");
        var grand = sheet.RowsUsed().Single(r => r.Cell(1).GetString() == VatRateSummaryWorkbook.GrandTotalLabel);
        grand.Cell(VatRateSummaryWorkbook.TaxableColumn).GetValue<decimal>().Should().Be(1_500_000m);
        grand.Cell(VatRateSummaryWorkbook.VatColumn).GetValue<decimal>().Should().Be(140_000m);
        sheet.RowsUsed().Should().Contain(r => r.Cell(1).GetString().Contains("1 hóa đơn ngoại tệ thiếu tỷ giá"));
        sheet.RowsUsed().Should().Contain(r => r.Cell(1).GetString().Contains("1 dòng chưa phân loại"));

        var first = sheet.RowsUsed().First(r => r.Cell(3).GetString() == "00000001");
        first.Cell(3).DataType.Should().Be(XLDataType.Text);
        first.Cell(4).DataType.Should().Be(XLDataType.DateTime);
        first.Cell(4).GetDateTime().Should().Be(new DateTime(2026, 11, 15));
        first.Cell(6).GetString().Should().Be("0012345678");
        first.Cell(6).DataType.Should().Be(XLDataType.Text);
        first.Cell(VatRateSummaryWorkbook.TaxableColumn).DataType.Should().Be(XLDataType.Number);
        first.Cell(5).Style.IncludeQuotePrefix.Should().BeTrue();
        first.Cell(5).HasFormula.Should().BeFalse();
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://x\")")]
    [InlineData("+1+1")]
    [InlineData("-2+3")]
    [InlineData("@SUM(A1)")]
    public void Line_Items_Should_Store_Formula_Like_Text_As_Plain_Text(string itemName)
    {
        using var workbook = new XLWorkbook(new MemoryStream(new ClosedXmlReportService().GenerateLineItems(
            new LineItemsReportData(new[] { LineRow(itemName, 1, 100_000m, 10_000m) }))));
        var cell = workbook.Worksheet(LineItemsWorkbook.SheetName).Cell(2, LineItemsWorkbook.ItemNameColumn);

        cell.GetString().Should().Be(itemName);
        cell.HasFormula.Should().BeFalse();
        cell.DataType.Should().Be(XLDataType.Text);
        cell.Style.IncludeQuotePrefix.Should().BeTrue();
    }

    [Fact]
    public void Line_Items_Should_Be_A_Flat_Sheet_With_One_Header_Row_And_Typed_Cells()
    {
        var rows = new[]
        {
            LineRow("Hàng hóa", 1, 1_000_000m, 100_000m),
            LineRow("Chiết khấu", 2, -100_000m, -10_000m),
            LineRow(ReportExportTexts.NoLinesItemName, null, 400_000m, 40_000m)
        };

        using var workbook = new XLWorkbook(new MemoryStream(new ClosedXmlReportService().GenerateLineItems(new LineItemsReportData(rows))));
        var sheet = workbook.Worksheet(LineItemsWorkbook.SheetName);

        workbook.Worksheets.Should().ContainSingle();
        sheet.MergedRanges.Should().BeEmpty();
        sheet.LastRowUsed()!.RowNumber().Should().Be(4);
        Enumerable.Range(1, LineItemsWorkbook.Headers.Length).Select(c => sheet.Cell(1, c).GetString())
            .Should().Equal(LineItemsWorkbook.Headers);
        sheet.Cell(2, 6).GetString().Should().Be("0012345678");
        sheet.Cell(2, 6).DataType.Should().Be(XLDataType.Text);
        sheet.Cell(2, 2).DataType.Should().Be(XLDataType.Text);
        sheet.Cell(2, 3).GetString().Should().Be("00000001");
        sheet.Cell(2, 4).DataType.Should().Be(XLDataType.DateTime);
        sheet.Cell(2, 11).DataType.Should().Be(XLDataType.Number);
        sheet.Cell(2, LineItemsWorkbook.LineTotalVndColumn).DataType.Should().Be(XLDataType.Number);
        sheet.Cell(3, LineItemsWorkbook.LineTotalVndColumn).GetValue<decimal>().Should().Be(-100_000m);
        sheet.Cell(4, 11).IsEmpty().Should().BeTrue();
        Enumerable.Range(2, 3).Sum(r => sheet.Cell(r, LineItemsWorkbook.VatVndColumn).GetValue<decimal>()).Should().Be(130_000m);
        sheet.RowsUsed().Should().NotContain(r => r.Cell(1).GetString().Contains("TỔNG"));
    }

    private static VatRateSummaryRow Row(VatRateGroup group, string label, string number, decimal? taxable, decimal? vat) =>
        new(group, label, "C26TEX", number, IssueDate, "=Nhà cung cấp hư cấu", "0012345678", taxable, vat, "Chứng từ thanh toán: Chưa xác nhận");

    private static LineItemsReportRow LineRow(string itemName, int? lineNo, decimal totalVnd, decimal vatVnd) =>
        new("Đầu vào", "C26TEX", "00000001", IssueDate, "Nhà cung cấp hư cấu", "0012345678", "Đã xác thực", "Chưa xác nhận",
            "1", "VND", lineNo, "Hàng hóa, dịch vụ", itemName, null, "Cái", 1m, totalVnd, 0m, totalVnd, "10%", vatVnd, 1m,
            totalVnd, vatVnd, string.Empty);
}
