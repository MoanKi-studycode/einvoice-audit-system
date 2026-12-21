using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Pdf;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace EInvoiceAudit.UnitTests;

public class PdfPigAndCrossCheckTests
{
    private readonly PdfPigInvoiceExtractor _extractor = new(NullLogger<PdfPigInvoiceExtractor>.Instance);
    private readonly PdfXmlCrossChecker _crossChecker = new();
    private readonly XmlInvoiceParser _xmlParser = new();

    [Fact]
    public void Extract_And_CrossCheck_Generated_Text_Pdf_With_Xml_Should_Pass()
    {
        var invoice = SyntheticCashRegisterInvoice.Invoice913;

        var pdfResult = _extractor.Extract(invoice.Pdf);
        AssertMisaPdfMatchesXml(pdfResult, _xmlParser.Parse(invoice.Xml));
        pdfResult.SellerTaxCode.Should().Be("099000000243");
        pdfResult.SerialCode.Should().Be("C26MGL");
        pdfResult.InvoiceNumber.Should().Be("00090913");
        pdfResult.TotalAmount.Should().Be(300000m);
        pdfResult.LookupCode.Should().Be("TESTLOOKUP13");
    }

    [SampleDataFact(SampleData.CashRegisterPdf, SampleData.CashRegisterXml)]
    public void Extract_And_CrossCheck_Real_Misa_Pdf_With_Xml_Should_Pass()
    {
        AssertMisaPdfMatchesXml(
            _extractor.Extract(SampleData.Read(SampleData.CashRegisterPdf)),
            _xmlParser.Parse(SampleData.Read(SampleData.CashRegisterXml)));
    }

    private void AssertMisaPdfMatchesXml(PdfExtractionResult pdfResult, ParsedInvoice xmlInvoice)
    {
        pdfResult.HasExtractableText.Should().BeTrue();
        pdfResult.HasPairingKey.Should().BeTrue();
        pdfResult.SellerTaxCode.Should().Be(xmlInvoice.Seller.TaxCode);
        pdfResult.TemplateCode.Should().Be("2");
        pdfResult.SerialCode.Should().Be(xmlInvoice.SerialCode);
        pdfResult.InvoiceNumber.Should().Be(xmlInvoice.InvoiceNumber);
        pdfResult.TotalAmount.Should().Be(xmlInvoice.Totals.TotalAmount);
        pdfResult.LookupCode.Should().NotBeNullOrEmpty().And.Be(xmlInvoice.LookupCode);

        _crossChecker.DetermineStandaloneStatus(pdfResult).Should().Be(AuditStatus.PENDING_XML);

        var outcome = _crossChecker.CrossCheck(pdfResult, xmlInvoice, roundingTolerance: 1m);
        outcome.Check.Status.Should().Be(AuditCheckStatus.PASS);
        outcome.RequiresManualReview.Should().BeFalse();
    }

    [Fact]
    public void CrossCheck_Should_Fail_With_TamperMismatch_When_Pdf_TotalAmount_Differs_From_Xml()
    {
        var xmlInvoice = _xmlParser.Parse(SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(totalAmount: 300000m).XmlBytes);
        var tamperedPdf = PdfPigInvoiceExtractor.ParseFromText("""
            Mã số thuế: 099000000243
            Ký hiệu: 2C26MGL
            Số: 00090913
            Cộng tiền bán hàng hóa, dịch vụ: 3.000.000
            """);

        var outcome = _crossChecker.CrossCheck(tamperedPdf, xmlInvoice, roundingTolerance: 1m);

        outcome.Check.Status.Should().Be(AuditCheckStatus.FAIL);
        outcome.Check.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(PdfXmlCrossChecker.TamperMismatchCode);
        XmlAuditEngine.ComputeOverallStatus(new[] { outcome.Check }).Should().Be(AuditStatus.INVALID);
    }

    [Fact]
    public void CrossCheck_Should_Fail_When_Pdf_InvoiceNumber_Differs_From_Xml()
    {
        var xmlInvoice = _xmlParser.Parse(SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(invoiceNumber: "00090913").XmlBytes);
        var mismatchedPdf = PdfPigInvoiceExtractor.ParseFromText("""
            Mã số thuế: 099000000243
            Ký hiệu: 2C26MGL
            Số: 00000999
            Cộng tiền bán hàng hóa, dịch vụ: 300.000
            """);

        var outcome = _crossChecker.CrossCheck(mismatchedPdf, xmlInvoice, roundingTolerance: 1m);

        outcome.Check.Status.Should().Be(AuditCheckStatus.FAIL);
        outcome.Check.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(PdfXmlCrossChecker.TamperMismatchCode);
    }

    [Theory]
    [InlineData("M2-26-99ZZ9-00009000999", "M2-26-99ZZ9-00009000992")]
    [InlineData("M2-26-99ZZ9-00009000992", null)]
    public void CrossCheck_Should_Warn_When_The_Tax_Authority_Code_Differs(string pdfMccqt, string? xmlMccqt)
    {
        var xmlInvoice = _xmlParser.Parse(SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(mccqt: xmlMccqt).XmlBytes);

        var outcome = _crossChecker.CrossCheck(PdfWithMccqt(pdfMccqt), xmlInvoice, roundingTolerance: 1m);

        outcome.Check.Status.Should().Be(AuditCheckStatus.WARNING);
        outcome.Check.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(PdfXmlCrossChecker.MccqtMismatchCode);
        outcome.Check.Details.Should().ContainKey("pdfMccqt").WhoseValue.Should().Be(pdfMccqt);
        outcome.Check.Details.Should().ContainKey("xmlMccqt").WhoseValue.Should().Be(xmlMccqt);
    }

    [Theory]
    [InlineData("Mã CQT: m2-26-99zz9-00009000992")]
    [InlineData("")]
    public void CrossCheck_Should_Pass_When_The_Tax_Authority_Code_Matches_Or_Is_Not_Printed(string mccqtLine)
    {
        var xmlInvoice = _xmlParser.Parse(SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice().XmlBytes);

        var outcome = _crossChecker.CrossCheck(PdfWithLine(mccqtLine), xmlInvoice, roundingTolerance: 1m);

        outcome.Check.Status.Should().Be(AuditCheckStatus.PASS);
    }

    [Fact]
    public void CrossCheck_Should_Still_Fail_When_Both_The_Total_And_The_Tax_Authority_Code_Differ()
    {
        var xmlInvoice = _xmlParser.Parse(SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(totalAmount: 500000m).XmlBytes);

        var outcome = _crossChecker.CrossCheck(PdfWithMccqt("M2-26-99ZZ9-00009000999"), xmlInvoice, roundingTolerance: 1m);

        outcome.Check.Status.Should().Be(AuditCheckStatus.FAIL);
        outcome.Check.Details!["mismatches"].Should().Contain("TOTAL_AMOUNT_MISMATCH").And.Contain("MCCQT_MISMATCH");
    }

    private static PdfExtractionResult PdfWithMccqt(string mccqt) => PdfWithLine($"Mã CQT: {mccqt}");

    private static PdfExtractionResult PdfWithLine(string line) => PdfPigInvoiceExtractor.ParseFromText($"""
        Mã số thuế: 099000000243
        {line}
        Ký hiệu: 2C26MGL
        Số: 00090913
        Cộng tiền bán hàng hóa, dịch vụ: 300.000
        """);

    [Fact]
    public void Extract_Should_Not_Call_A_Password_Protected_Pdf_Unreadable()
    {
        var zeros = new string('0', 64);
        var encrypted = System.Text.Encoding.ASCII.GetBytes(
            System.Text.Encoding.ASCII.GetString(InvoicePdfFactory.CreateBlankScannedPdf()).Replace(
                "/Root 1 0 R >>",
                $"/Root 1 0 R /ID [<{zeros}> <{zeros}>] /Encrypt << /Filter /Standard /V 1 /R 2 /O <{zeros}> /U <{zeros}> /P -4 >> >>"));

        var result = _extractor.Extract(encrypted);

        result.HasExtractableText.Should().BeFalse();
        result.Notes.Should().ContainSingle().Which.Should().StartWith("PDF_PARSE_ERROR");
        result.IsUnreadable.Should().BeFalse();
    }

    [Theory]
    [InlineData("Mã số thuế: 9900000202", "Mã số thuế: 9900000909", "BUYER_TAX_CODE_MISMATCH: PDF=9900000909 vs XML=9900000202")]
    [InlineData("Mã số thuế: 9900000202", "Mã số thuế:", "BUYER_TAX_CODE_MISMATCH: PDF=- vs XML=9900000202")]
    [InlineData("Trường Đại Học Thử Nghiệm", "Người Giả Mạo", "BUYER_NAME_MISMATCH: PDF=Người Giả Mạo vs XML=Trường Đại Học Thử Nghiệm")]
    [InlineData("người mua hàng:", "người mua hàng: Người Thêm Vào", "BUYER_NAME_MISMATCH: PDF=Trường Đại Học Thử Nghiệm / Người Thêm Vào vs XML=Trường Đại Học Thử Nghiệm")]
    [InlineData("1,00 300.000 300.000", "3,00 100.000 300.000", "LINE_ITEMS_MISMATCH: LINES=1")]
    [InlineData("1,00 300.000 300.000", "300.000", "LINE_ITEMS_MISMATCH: LINES=1")]
    [InlineData("1,00 300.000 300.000", "1,00 300.000 300.000\n2 Quà Cái 1,00 50.000 50.000", "LINE_ITEMS_EXTRA: COUNT=1")]
    public void CrossCheck_Should_Warn_When_Buyer_Or_Line_Items_On_The_Pdf_Are_Edited(string original, string edited, string expectedMismatch)
    {
        MisaLayoutText.Split(original).Should().HaveCount(2);

        var check = CrossCheckText(MisaLayoutText.Replace(original, edited));

        check.Status.Should().Be(AuditCheckStatus.WARNING);
        check.Details!["errorCode"].Should().Be("PDF_CONTENT_MISMATCH");
        check.Details["mismatches"].Should().Be(expectedMismatch);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("Trường Đại Học Thử Nghiệm", "TRƯỜNG ĐẠI HỌC\nTHỬ NGHIỆM")]
    [InlineData("1 Hoa tươi Bó 1,00", "1 Hoa tươi\nnhập khẩu Bó 1,000")]
    [InlineData("Thành tiền\n", "Thành tiền\n1 2 3 4 5 6\n")]
    public void CrossCheck_Should_Pass_And_List_Every_Compared_Field_When_The_Pdf_Is_Untouched(string original, string variant)
    {
        var check = CrossCheckText(original.Length == 0 ? MisaLayoutText : MisaLayoutText.Replace(original, variant));

        check.Status.Should().Be(AuditCheckStatus.PASS);
        check.Details!["comparedFields"].Should().Be(
            "seller_tax_code, serial_code, invoice_number, total_amount, buyer_tax_code, buyer_name, line_items");
    }

    [Fact]
    public void CrossCheck_Should_Not_Claim_Fields_It_Could_Not_Locate_On_The_Pdf()
    {
        var check = CrossCheckText("""
            Mã số thuế: 099000000243
            Ký hiệu: 2C26MGL
            Số: 00090913
            Cộng tiền bán hàng hóa, dịch vụ: 300.000
            """);

        check.Status.Should().Be(AuditCheckStatus.PASS);
        check.Details!["comparedFields"].Should().Be("seller_tax_code, serial_code, invoice_number, total_amount");
    }

    private const string MisaLayoutText =
        "HỘ KINH DOANH MẪU THỊ GIẢ LẬP\nMã số thuế: 099000000243\nTên đơn vị: Trường Đại Học Thử Nghiệm\n" +
        "Họ và tên người mua hàng:\nMã số thuế: 9900000202\nĐịa chỉ: Tỉnh Thử Nghiệm\nHình thức thanh toán: TM/CK\n" +
        "Ký hiệu: 2C26MGL\nSố: 00090913\nSTT Tên hàng hóa, dịch vụ Đơn vị tính Số lượng Đơn giá Thành tiền\n" +
        "1 Hoa tươi Bó 1,00 300.000 300.000\nCộng tiền bán hàng hóa, dịch vụ: 300.000\n";

    private AuditCheckResult CrossCheckText(string text)
    {
        var xmlInvoice = _xmlParser.Parse(SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice().XmlBytes);
        return _crossChecker.CrossCheck(PdfPigInvoiceExtractor.ParseFromText(text), xmlInvoice, roundingTolerance: 1m).Check;
    }

    [Fact]
    public void Extract_Scanned_Blank_Pdf_Should_Not_Crash_And_Route_To_ManualReview()
    {
        var scannedPdfBytes = InvoicePdfFactory.CreateBlankScannedPdf();
        var pdfResult = _extractor.Extract(scannedPdfBytes);
        pdfResult.IsUnreadable.Should().BeFalse();

        pdfResult.HasExtractableText.Should().BeFalse();
        pdfResult.HasPairingKey.Should().BeFalse();
        _crossChecker.DetermineStandaloneStatus(pdfResult).Should().Be(AuditStatus.MANUAL_REVIEW);

        var xmlInvoice = _xmlParser.Parse(SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice().XmlBytes);
        var outcome = _crossChecker.CrossCheck(pdfResult, xmlInvoice, roundingTolerance: 1m);
        outcome.Check.Status.Should().Be(AuditCheckStatus.WARNING);
        outcome.RequiresManualReview.Should().BeTrue();
    }

    [Theory]
    [InlineData("300.000", "300000")]
    [InlineData("1.300.000", "1300000")]
    [InlineData("1.300.000,50", "1300000.50")]
    [InlineData("1,300,000.50", "1300000.50")]
    [InlineData("209000", "209000")]
    public void ParseVietnameseAmount_Should_Handle_All_Common_Formats(string raw, string expectedDecimal)
    {
        var expected = decimal.Parse(expectedDecimal, System.Globalization.CultureInfo.InvariantCulture);
        PdfPigInvoiceExtractor.ParseVietnameseAmount(raw).Should().Be(expected);
    }
}
