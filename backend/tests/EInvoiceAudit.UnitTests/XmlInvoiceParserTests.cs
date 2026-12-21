using EInvoiceAudit.Application.Common.Models;
using System.Globalization;
using System.Text;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class XmlInvoiceParserTests
{
    private readonly XmlInvoiceParser _parser = new();

    [Fact]
    public void Parse_Generated_Misa_CashRegister_Xml_Should_Extract_All_Fields_As_Decimal()
    {
        var xml = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice().XmlBytes;
        var invoice = _parser.Parse(xml);

        AssertMisaCashRegister(invoice, xml);
        invoice.SerialCode.Should().Be("C26MGL");
        invoice.InvoiceNumber.Should().Be("00090913");
        invoice.IssueDate.Should().Be(new DateOnly(2026, 11, 25));
        invoice.Mccqt.Should().Be("M2-26-99ZZ9-00009000992");
        invoice.Seller.TaxCode.Should().Be("099000000243");
        invoice.Seller.Name.Should().Contain("MẪU THỊ GIẢ LẬP");
        invoice.Buyer.TaxCode.Should().Be("9900000202");
        invoice.Totals.TotalAmount.Should().Be(300000m);
        invoice.Items[0].UnitPrice.Should().Be(300000m);
        invoice.Items[0].LineTotal.Should().Be(300000m);
    }

    [SampleDataFact(SampleData.CashRegisterXml)]
    public void Parse_Real_Misa_CashRegister_Xml_Should_Extract_All_Fields_As_Decimal()
    {
        var xml = SampleData.Read(SampleData.CashRegisterXml);

        AssertMisaCashRegister(_parser.Parse(xml), xml);
    }

    private static void AssertMisaCashRegister(ParsedInvoice invoice, byte[] xml)
    {
        invoice.TemplateCode.Should().Be("2");
        invoice.SerialCode.Should().Be(Text(xml, "KHHDon"));
        invoice.InvoiceNumber.Should().Be(Text(xml, "SHDon"));
        invoice.IssueDate.Should().Be(DateOnly.Parse(Text(xml, "NLap"), CultureInfo.InvariantCulture));
        invoice.IsCashRegisterInvoice.Should().BeTrue();
        invoice.Mccqt.Should().Be(Text(xml, "MCCQT"));
        invoice.Seller.TaxCode.Should().Be(Text(xml, "NDHDon", "NBan", "MST"));
        invoice.Seller.Name.Should().Be(Text(xml, "NDHDon", "NBan", "Ten"));
        invoice.Buyer.TaxCode.Should().Be(Text(xml, "NDHDon", "NMua", "MST"));
        invoice.Totals.TotalAmount.Should().Be(Amount(xml, "TToan", "TgTTTBSo"));
        invoice.Items.Should().HaveCount(1);
        invoice.Items[0].Quantity.Should().Be(1m);
        invoice.Items[0].UnitPrice.Should().Be(Amount(xml, "HHDVu", "DGia"));
        invoice.Items[0].LineTotal.Should().Be(Amount(xml, "HHDVu", "ThTien"));
        invoice.HasSellerSignature.Should().BeTrue();
        invoice.HasTaxAuthoritySignature.Should().BeFalse();
    }

    [SampleDataFact(SampleData.VatXml)]
    public void Parse_Real_Viettel_Xml_Should_Extract_Vat_And_Totals()
    {
        var xml = SampleData.Read(SampleData.VatXml);
        var invoice = _parser.Parse(xml);

        invoice.TemplateCode.Should().Be("1");
        invoice.SerialCode.Should().Be(Text(xml, "KHHDon"));
        invoice.InvoiceNumber.Should().Be(Text(xml, "SHDon"));
        invoice.IsCashRegisterInvoice.Should().BeFalse();
        invoice.Seller.TaxCode.Should().Be(Text(xml, "NDHDon", "NBan", "MST"));
        invoice.Totals.TotalBeforeTax.Should().Be(Amount(xml, "TToan", "TgTCThue"));
        invoice.Totals.TotalVat.Should().Be(Amount(xml, "TToan", "TgTThue")).And.BePositive();
        invoice.Totals.TotalAmount.Should().Be(Amount(xml, "TToan", "TgTTTBSo"));
        invoice.Items.Should().HaveCount(1);
        invoice.Items[0].VatRate.Should().Be("10%");
        invoice.Items[0].VatAmount.Should().Be(Amount(xml, "TToan", "TgTThue"));
    }

    private static string Text(byte[] xml, params string[] path)
    {
        var value = SampleData.XmlValue(xml, path);
        value.Should().NotBeNullOrEmpty();
        return value!;
    }

    private static decimal Amount(byte[] xml, params string[] path) =>
        decimal.Parse(Text(xml, path), CultureInfo.InvariantCulture);

    [Fact]
    public void Parse_TDiep_Wrapped_Xml_Should_Locate_Nested_HDon_And_TTHDLQuan()
    {
        const string wrappedXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <TDiep>
              <TTChung><PBan>2.1.0</PBan><MLTDiep>200</MLTDiep></TTChung>
              <DLieu>
                <HDon>
                  <DLHDon Id="ENV-001">
                    <TTChung>
                      <PBan>2.1.0</PBan>
                      <THDon>Hóa đơn giá trị gia tăng</THDon>
                      <KHMSHDon>1</KHMSHDon>
                      <KHHDon>C26TAA</KHHDon>
                      <SHDon>00000102</SHDon>
                      <NLap>2026-11-26</NLap>
                      <DVTTe>VND</DVTTe>
                      <TGia>1</TGia>
                      <TTHDLQuan>
                        <TCHDon>1</TCHDon>
                        <LHDCLQuan>1</LHDCLQuan>
                        <KHMSHDCLQuan>1</KHMSHDCLQuan>
                        <KHHDCLQuan>C26TAA</KHHDCLQuan>
                        <SHDCLQuan>00000101</SHDCLQuan>
                        <NLHDCLQuan>2026-11-20</NLHDCLQuan>
                        <GChu>Thay thế hóa đơn sai thông tin</GChu>
                      </TTHDLQuan>
                    </TTChung>
                    <NDHDon>
                      <NBan><Ten>CÔNG TY ABC</Ten><MST>0312345678</MST></NBan>
                      <NMua><Ten>CÔNG TY XYZ</Ten><MST>0109876543</MST></NMua>
                      <DSHHDVu>
                        <HHDVu><TChat>1</TChat><STT>1</STT><THHDVu>Phần mềm</THHDVu><SLuong>2</SLuong><DGia>500000</DGia><ThTien>1000000</ThTien><TSuat>10%</TSuat><TThue>100000</TThue></HHDVu>
                      </DSHHDVu>
                      <TToan><TgTCThue>1000000</TgTCThue><TgTThue>100000</TgTThue><TTCKTMai>0</TTCKTMai><TgTTTBSo>1100000</TgTTTBSo></TToan>
                    </NDHDon>
                  </DLHDon>
                </HDon>
              </DLieu>
            </TDiep>
            """;

        var invoice = _parser.Parse(Encoding.UTF8.GetBytes(wrappedXml));

        invoice.IsWrappedInTDiep.Should().BeTrue();
        invoice.LookupCode.Should().Be("ENV-001");
        invoice.RelatedInvoice.Should().NotBeNull();
        invoice.RelatedInvoice!.IsReplacement.Should().BeTrue();
        invoice.RelatedInvoice.InvoiceNumber.Should().Be("00000101");
        invoice.RelatedInvoice.IssueDate.Should().Be(new DateOnly(2026, 11, 20));
        invoice.Totals.TotalAmount.Should().Be(1100000m);
    }

    [Fact]
    public void Parse_Should_Reject_Xxe_And_BillionLaughs_Dtd_Injection()
    {
        const string xxePayload = """
            <?xml version="1.0" encoding="utf-8"?>
            <!DOCTYPE foo [
              <!ENTITY xxe SYSTEM "file:///etc/passwd">
            ]>
            <HDon><DLHDon><TTChung><KHMSHDon>&xxe;</KHMSHDon></TTChung></DLHDon></HDon>
            """;

        var act = () => _parser.Parse(Encoding.UTF8.GetBytes(xxePayload));
        var ex = act.Should().Throw<SecurityValidationException>().Which;
        ex.ErrorCode.Should().Be("XML_DTD_PROHIBITED");
        ex.StatusCode.Should().Be(400);
    }
}
