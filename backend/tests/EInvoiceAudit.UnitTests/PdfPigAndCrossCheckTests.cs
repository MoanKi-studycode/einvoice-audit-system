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

        AssertMisaPdfMatchesXml(_extractor.Extract(invoice.Pdf), _xmlParser.Parse(invoice.Xml));
    }

    [SampleDataFact("2C26MYY_00000913.pdf", "2C26MYY_00000913.xml")]
    public void Extract_And_CrossCheck_Real_Misa_Pdf_With_Xml_Should_Pass()
    {
        AssertMisaPdfMatchesXml(
            _extractor.Extract(SampleData.Read("2C26MYY_00000913.pdf")),
            _xmlParser.Parse(SampleData.Read("2C26MYY_00000913.xml")));
    }

    private void AssertMisaPdfMatchesXml(PdfExtractionResult pdfResult, ParsedInvoice xmlInvoice)
    {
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

    [Theory]
    [InlineData("M2-26-76AH1-00003000999", "M2-26-76AH1-00003000992")]
    [InlineData("M2-26-76AH1-00003000992", null)]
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
    [InlineData("Mã CQT: m2-26-76ah1-00003000992")]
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

        var outcome = _crossChecker.CrossCheck(PdfWithMccqt("M2-26-76AH1-00003000999"), xmlInvoice, roundingTolerance: 1m);

        outcome.Check.Status.Should().Be(AuditCheckStatus.FAIL);
        outcome.Check.Details!["mismatches"].Should().Contain("TOTAL_AMOUNT_MISMATCH").And.Contain("MCCQT_MISMATCH");
    }

    private static PdfExtractionResult PdfWithMccqt(string mccqt) => PdfWithLine($"Mã CQT: {mccqt}");

    private static PdfExtractionResult PdfWithLine(string line) => PdfPigInvoiceExtractor.ParseFromText($"""
        Mã số thuế: 056169000243
        {line}
        Ký hiệu: 2C26MYY
        Số: 00000913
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
