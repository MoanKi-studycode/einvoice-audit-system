using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Pdf;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.UnitTests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace EInvoiceAudit.UnitTests;

public class PdfPigAndCrossCheckTests
{
    private readonly PdfPigInvoiceExtractor _extractor = new(NullLogger<PdfPigInvoiceExtractor>.Instance);
    private readonly PdfXmlCrossChecker _crossChecker = new();
    private readonly XmlInvoiceParser _xmlParser = new();

    [Fact]
    public void Extract_And_CrossCheck_Real_Misa_Pdf_With_Xml_Should_Pass()
    {
        var pdfBytes = SampleDataLocator.TryReadBytes("2C26MYY_00000913.pdf");
        var xmlBytes = SampleDataLocator.TryReadBytes("2C26MYY_00000913.xml");

        PdfExtractionResult pdfResult;
        ParsedInvoice xmlInvoice;

        if (pdfBytes is not null && xmlBytes is not null)
        {
            pdfResult = _extractor.Extract(pdfBytes);
            xmlInvoice = _xmlParser.Parse(xmlBytes);
        }
        else
        {
            const string sampleText = """
                HỘ KINH DOANH LẠI THỊ NGỌC LAN
                Mã số thuế: 056169000243
                Ngày 25 tháng 11 năm 2026
                Mã CQT: M2-26-76AH1-00003000992
                Ký hiệu: 2C26MYY
                Số: 00000913
                Cộng tiền bán hàng hóa, dịch vụ: 300.000
                Mã tra cứu: DQFVHEAR9WAJ
                """;
            pdfResult = PdfPigInvoiceExtractor.ParseFromText(sampleText);
            xmlInvoice = _xmlParser.Parse(SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice().XmlBytes);
        }

        pdfResult.HasExtractableText.Should().BeTrue();
        pdfResult.HasPairingKey.Should().BeTrue();
        pdfResult.SellerTaxCode.Should().Be("056169000243");
        pdfResult.TemplateCode.Should().Be("2");
        pdfResult.SerialCode.Should().Be("C26MYY");
        pdfResult.InvoiceNumber.Should().Be("00000913");
        pdfResult.TotalAmount.Should().Be(300000m);
        pdfResult.LookupCode.Should().Be("DQFVHEAR9WAJ");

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
            Mã số thuế: 056169000243
            Ký hiệu: 2C26MYY
            Số: 00000913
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
        var xmlInvoice = _xmlParser.Parse(SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(invoiceNumber: "00000913").XmlBytes);
        var mismatchedPdf = PdfPigInvoiceExtractor.ParseFromText("""
            Mã số thuế: 056169000243
            Ký hiệu: 2C26MYY
            Số: 00000999
            Cộng tiền bán hàng hóa, dịch vụ: 300.000
            """);

        var outcome = _crossChecker.CrossCheck(mismatchedPdf, xmlInvoice, roundingTolerance: 1m);

        outcome.Check.Status.Should().Be(AuditCheckStatus.FAIL);
        outcome.Check.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(PdfXmlCrossChecker.TamperMismatchCode);
    }

    [Fact]
    public void Extract_Scanned_Blank_Pdf_Should_Not_Crash_And_Route_To_ManualReview()
    {
        var scannedPdfBytes = SignedInvoiceXmlFactory.CreateBlankScannedPdf();
        var pdfResult = _extractor.Extract(scannedPdfBytes);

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
