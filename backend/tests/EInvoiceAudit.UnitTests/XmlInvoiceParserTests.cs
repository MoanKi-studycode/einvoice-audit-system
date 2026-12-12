using EInvoiceAudit.Application.Common.Models;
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
        AssertMisaCashRegister913(_parser.Parse(SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice().XmlBytes));
    }

    [SampleDataFact("2C26MYY_00000913.xml")]
    public void Parse_Real_Misa_CashRegister_Xml_Should_Extract_All_Fields_As_Decimal()
    {
        AssertMisaCashRegister913(_parser.Parse(SampleData.Read("2C26MYY_00000913.xml")));
    }

    private static void AssertMisaCashRegister913(ParsedInvoice invoice)
    {
        invoice.TemplateCode.Should().Be("2");
        invoice.SerialCode.Should().Be("C26MYY");
        invoice.InvoiceNumber.Should().Be("00000913");
        invoice.IssueDate.Should().Be(new DateOnly(2026, 11, 25));
        invoice.IsCashRegisterInvoice.Should().BeTrue();
        invoice.Mccqt.Should().Be("M2-26-76AH1-00003000992");
        invoice.Seller.TaxCode.Should().Be("056169000243");
        invoice.Seller.Name.Should().Contain("LẠI THỊ NGỌC LAN");
        invoice.Buyer.TaxCode.Should().Be("4200433424");
        invoice.Totals.TotalAmount.Should().Be(300000m);
        invoice.Items.Should().HaveCount(1);
        invoice.Items[0].Quantity.Should().Be(1m);
        invoice.Items[0].UnitPrice.Should().Be(300000m);
        invoice.Items[0].LineTotal.Should().Be(300000m);
        invoice.HasSellerSignature.Should().BeTrue();
        invoice.HasTaxAuthoritySignature.Should().BeFalse();
    }

    [SampleDataFact("k058_gmts_lanltn-1026-K26DAB66606012.xml")]
    public void Parse_Real_Viettel_Xml_Should_Extract_Vat_And_Totals()
    {
        var invoice = _parser.Parse(SampleData.Read("k058_gmts_lanltn-1026-K26DAB66606012.xml"));

        invoice.TemplateCode.Should().Be("1");
        invoice.SerialCode.Should().Be("K26DAB");
        invoice.InvoiceNumber.Should().Be("66606012");
        invoice.IsCashRegisterInvoice.Should().BeFalse();
        invoice.Seller.TaxCode.Should().Be("0100109106");
        invoice.Totals.TotalBeforeTax.Should().Be(190000m);
        invoice.Totals.TotalVat.Should().Be(19000m);
        invoice.Totals.TotalAmount.Should().Be(209000m);
        invoice.Items.Should().HaveCount(1);
        invoice.Items[0].VatRate.Should().Be("10%");
        invoice.Items[0].VatAmount.Should().Be(19000m);
    }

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
