using System.IO.Compression;
using ClosedXML.Excel;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Infrastructure.Excel;
using EInvoiceAudit.Infrastructure.Security;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.UnitTests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public class Phase4ServicesTests
{
    [Fact]
    public void DataMaskingService_Should_Mask_12Digit_TaxCode_And_BankAccount_For_Owner_Only()
    {
        var service = new DataMaskingService();
        var settings = new CompanySettings(MaskSensitiveFieldsForOwner: true);

        service.ShouldMask(UserRole.OWNER, settings).Should().BeTrue();
        service.ShouldMask(UserRole.ADMIN, settings).Should().BeFalse();
        service.ShouldMask(UserRole.ACCOUNTANT, settings).Should().BeFalse();

        // 12-digit personal CCCD / household tax code -> masked
        service.MaskTaxCode("056169000243", shouldMask: true).Should().Be("056******243");
        service.MaskTaxCode("056169000243", shouldMask: false).Should().Be("056169000243");

        // 10-digit corporate MST -> NOT personal CCCD, left unmasked
        service.MaskTaxCode("4200433424", shouldMask: true).Should().Be("4200433424");
        service.MaskTaxCode("0100109106-001", shouldMask: true).Should().Be("0100109106-001");

        // Bank account -> masked leaving last 4 digits
        service.MaskBankAccount("19034567890123", shouldMask: true).Should().Be("**********0123");
        service.MaskBankAccount("1234", shouldMask: true).Should().Be("****");
        service.MaskBankAccount("19034567890123", shouldMask: false).Should().Be("19034567890123");
    }

    [Fact]
    public void GdtExcelParser_Should_Parse_Vietnamese_Headers_Combined_Serial_And_Skip_Summary_Row()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("BangKe");
        ws.Cell(1, 1).Value = "TỔNG CỤC THUẾ — DANH SÁCH HÓA ĐƠN ĐIỆN TỬ";
        ws.Cell(2, 1).Value = "Kỳ tra cứu: 01/11/2026 - 30/11/2026";

        // Header row at row 4
        ws.Cell(4, 1).Value = "STT";
        ws.Cell(4, 2).Value = "Ký hiệu hóa đơn";
        ws.Cell(4, 3).Value = "Số hóa đơn";
        ws.Cell(4, 4).Value = "Ngày lập";
        ws.Cell(4, 5).Value = "MST người bán";
        ws.Cell(4, 6).Value = "Tên người bán";
        ws.Cell(4, 7).Value = "Tổng tiền chưa thuế";
        ws.Cell(4, 8).Value = "Tổng tiền thuế";
        ws.Cell(4, 9).Value = "Tổng tiền thanh toán";
        ws.Cell(4, 10).Value = "Trạng thái hóa đơn";

        // Data row 1 with combined Circular 78 serial (2C26MYY)
        ws.Cell(5, 1).Value = 1;
        ws.Cell(5, 2).Value = "2C26MYY";
        ws.Cell(5, 3).Value = "00000913";
        ws.Cell(5, 4).Value = "25/11/2026";
        ws.Cell(5, 5).Value = "056169000243";
        ws.Cell(5, 6).Value = "HỘ KINH DOANH LẠI THỊ NGỌC LAN";
        ws.Cell(5, 7).Value = 300000m;
        ws.Cell(5, 8).Value = 0m;
        ws.Cell(5, 9).Value = "300.000";
        ws.Cell(5, 10).Value = "Hóa đơn mới";

        // Summary footer row (must be skipped)
        ws.Cell(6, 1).Value = "Tổng cộng";
        ws.Cell(6, 9).Value = 300000m;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var parser = new GdtExcelParser();
        var records = parser.Parse(ms);

        records.Should().HaveCount(1);
        var rec = records[0];
        rec.SellerTaxCode.Should().Be("056169000243");
        rec.TemplateCode.Should().Be("2");
        rec.SerialCode.Should().Be("C26MYY");
        rec.InvoiceNumber.Should().Be("00000913");
        rec.IssueDate.Should().Be(new DateOnly(2026, 11, 25));
        rec.TotalBeforeTax.Should().Be(300000m);
        rec.TotalVat.Should().Be(0m);
        rec.TotalAmount.Should().Be(300000m);
    }

    [Fact]
    public void GdtExcelParser_Should_Throw_DomainException_When_Required_Headers_Missing()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Invalid");
        ws.Cell(1, 1).Value = "ColumnA";
        ws.Cell(1, 2).Value = "ColumnB";

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var parser = new GdtExcelParser();
        var act = () => parser.Parse(ms);
        act.Should().Throw<DomainException>()
            .Which.ErrorCode.Should().Be("INVALID_GDT_EXCEL_HEADERS");
    }

    [Fact]
    public async Task GdtZipXmlParser_Should_Parse_Signed_Xml_And_Reject_ZipSlip()
    {
        var guard = new FileSecurityGuard(
            Options.Create(new UploadLimitsOptions()),
            NullLogger<FileSecurityGuard>.Instance);
        var xmlParser = new XmlInvoiceParser();
        var zipParser = new GdtZipXmlParser(guard, xmlParser);

        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            invoiceNumber: "00000999",
            totalAmount: 450000m);

        // Valid ZIP
        using (var zipStream = new MemoryStream())
        {
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("2C26MYY_00000999.xml");
                await using var entryStream = entry.Open();
                await entryStream.WriteAsync(generated.XmlBytes);
            }

            zipStream.Position = 0;
            var records = await zipParser.ParseAsync(zipStream);
            records.Should().HaveCount(1);
            records[0].InvoiceNumber.Should().Be("00000999");
            records[0].TotalAmount.Should().Be(450000m);
        }

        // Malicious Zip Slip ZIP
        using (var evilZip = new MemoryStream())
        {
            using (var archive = new ZipArchive(evilZip, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("../../evil.xml");
                await using var entryStream = entry.Open();
                await entryStream.WriteAsync(generated.XmlBytes);
            }

            evilZip.Position = 0;
            var act = () => zipParser.ParseAsync(evilZip);
            (await act.Should().ThrowAsync<SecurityValidationException>())
                .Which.ErrorCode.Should().Be("ZIP_SLIP_DETECTED");
        }
    }

    [Fact]
    public void ClosedXmlReportService_Should_Generate_Readable_Statement_With_Exact_Decimal_Totals()
    {
        var generator = new ClosedXmlReportService();
        var reportData = new ExcelReportData(
            CompanyName: "Hộ kinh doanh Test",
            CompanyTaxCode: "056169000243",
            Direction: "OUTPUT",
            FromDate: new DateOnly(2026, 11, 1),
            ToDate: new DateOnly(2026, 11, 30),
            OnlyVerified: true,
            GeneratedAtUtc: new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero),
            Rows: new[]
            {
                new ExcelReportRow(1, "OUTPUT", "2", "C26MYY", "00000913", new DateOnly(2026, 11, 25),
                    "056169000243", "HKD Lan", "4200433424", "ĐH Nha Trang", "M2-26-76AH1-00003000992",
                    300000m, 0m, 0m, 300000m, "ORIGINAL", "VERIFIED"),
                new ExcelReportRow(2, "OUTPUT", "2", "C26MYY", "00000914", new DateOnly(2026, 11, 26),
                    "056169000243", "HKD Lan", "4200433424", "ĐH Nha Trang", "M2-26-76AH1-00003000993",
                    1300000m, 0m, 0m, 1300000m, "ORIGINAL", "VERIFIED")
            });

        var bytes = generator.GenerateInvoiceStatement(reportData);
        bytes.Length.Should().BeGreaterThan(1000);

        using var ms = new MemoryStream(bytes);
        using var wb = new XLWorkbook(ms);
        var ws = wb.Worksheet("BangKeHoaDon");
        ws.Cell(1, 1).GetString().Should().Contain("BẢNG KÊ HÓA ĐƠN ĐẦU RA");
        ws.Cell(6, 5).GetString().Should().Be("00000913");
        ws.Cell(7, 5).GetString().Should().Be("00000914");
        ws.Cell(8, 1).GetString().Should().Be("TỔNG CỘNG");
        ws.Cell(8, 15).GetValue<decimal>().Should().Be(1600000m);
    }
}
