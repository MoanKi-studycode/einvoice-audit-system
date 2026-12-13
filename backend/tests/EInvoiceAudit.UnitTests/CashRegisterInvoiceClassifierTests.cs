using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.TestFixtures;
using EInvoiceAudit.Infrastructure.XmlAudit;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class CashRegisterInvoiceClassifierTests
{
    private readonly XmlInvoiceParser _parser = new();

    [Theory]
    [InlineData("C26MYY", null, true)]
    [InlineData("C26MAA", null, true)]
    [InlineData("c26maa", null, true)]
    [InlineData(" C26MAA ", null, true)]
    [InlineData("C26TAA", "M1-26-76AH1-00003000992", true)]
    [InlineData("C26TAA", "M2-26-76AH1-00003000992", true)]
    [InlineData("C26TAA", "m2-26-76AH1-00003000992", true)]
    [InlineData("C26TAA", " M1-26-76AH1-00003000992", true)]
    [InlineData("C26TAA", null, false)]
    [InlineData("C26TAA", "", false)]
    [InlineData("C26TAA", "001234567890ABCDEF", false)]
    [InlineData("C26TAA", "M3-26-76AH1-00003000992", false)]
    [InlineData("C26TAA", "M126-76AH1-00003000992", false)]
    [InlineData("K26DAB", null, false)]
    [InlineData("C26", null, false)]
    [InlineData("", null, false)]
    [InlineData(null, null, false)]
    [InlineData("M26TAA", null, false)]
    public void IsCashRegister_Should_Follow_Tt78_Serial_Marker_Or_Mccqt_Prefix(string? serialCode, string? mccqt, bool expected)
    {
        CashRegisterInvoiceClassifier.IsCashRegister(serialCode, mccqt).Should().Be(expected);
    }

    [Theory]
    [InlineData("2", "C26TAA", null, false)]
    [InlineData("2", "C26TAA", "001234567890ABCDEF", false)]
    [InlineData("2", "K26TAA", null, false)]
    [InlineData("1", "C26MAA", "M1-26-76AH1-00003000992", true)]
    [InlineData("1", "C26MAA", null, true)]
    [InlineData("2", "C26MYY", "M2-26-76AH1-00003000992", true)]
    [InlineData("1", "C26TAA", "M1-26-76AH1-00003000992", true)]
    [InlineData("1", "C26TAA", null, false)]
    public void Parsed_Invoice_Template_Code_Alone_Must_Not_Mark_Cash_Register(
        string templateCode,
        string serialCode,
        string? mccqt,
        bool expected)
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: templateCode,
            serialCode: serialCode,
            mccqt: mccqt);

        var invoice = _parser.Parse(generated.XmlBytes);

        invoice.TemplateCode.Should().Be(templateCode);
        invoice.SerialCode.Should().Be(serialCode);
        invoice.IsCashRegisterInvoice.Should().Be(expected);
    }
}
