using System.Text;
using EInvoiceAudit.Infrastructure.XmlAudit;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class PaymentMethodParsingTests
{
    [Theory]
    [InlineData("<HTTToan>TM/CK</HTTToan>", "TM/CK")]
    [InlineData("<HTTToan>Tiền mặt</HTTToan>", "Tiền mặt")]
    [InlineData("<HTTToan></HTTToan>", null)]
    [InlineData("", null)]
    public void Parse_Should_Read_Declared_Payment_Method(string element, string? expected)
    {
        var xml = $"""
            <HDon><DLHDon Id="x"><TTChung><KHMSHDon>1</KHMSHDon><KHHDon>C26TAA</KHHDon><SHDon>1</SHDon><NLap>2026-03-06</NLap>{element}</TTChung>
            <NDHDon><NBan><Ten>CÔNG TY GIẢ LẬP</Ten><MST>0100000001</MST></NBan><TToan><TgTTTBSo>1000</TgTTTBSo></TToan></NDHDon></DLHDon></HDon>
            """;

        new XmlInvoiceParser().Parse(Encoding.UTF8.GetBytes(xml)).PaymentMethod.Should().Be(expected);
    }
}
