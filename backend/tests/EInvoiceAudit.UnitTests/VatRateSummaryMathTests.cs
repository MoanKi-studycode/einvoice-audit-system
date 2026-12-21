using System.Text;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class VatRateSummaryMathTests
{
    private static readonly MathRuleContext OutputContext = new(InvoiceDirection.OUTPUT, 1m, "9900000909", null);

    private readonly MathRuleEngine _engine = new();
    private readonly XmlInvoiceParser _parser = new();

    [Theory]
    [InlineData(-200000, -20000)]
    [InlineData(200000, 20000)]
    public void Discount_Line_With_Own_Vat_Should_Reduce_Vat_Total_Whatever_Its_Sign(int discountBase, int discountVat)
    {
        var items = new[]
        {
            Goods(1, 3m, 400000m, 1200000m, "10%", 120000m),
            Goods(2, 1m, 800000m, 800000m, "10%", 80000m),
            new ParsedInvoiceItem(3, 3, "CK", "Chiết khấu thương mại cuối kỳ", null, null, null, null, null, "10%", discountVat, discountBase)
        };
        var invoice = BuildParsed(
            items: items,
            totals: new ParsedTotals(1800000m, 180000m, 200000m, 1980000m, null, new[]
            {
                new ParsedVatRateSummary("10%", 1800000m, 180000m)
            }));

        var result = _engine.Evaluate(invoice, OutputContext);

        result.Check.Status.Should().Be(AuditCheckStatus.PASS);
        result.Check.Details!["totalVat"].Should().Be("180000");
        result.Check.Details["vatRateSummary"].Should().Be("MATCHED");
    }

    [Fact]
    public void Discount_Line_With_Wrong_Vat_Should_Fail_Line_Vat_Check()
    {
        var items = new[]
        {
            Goods(1, 2m, 1000000m, 2000000m, "10%", 200000m),
            new ParsedInvoiceItem(2, 3, "CK", "Chiết khấu thương mại", null, null, null, null, null, "10%", 30000m, 200000m)
        };
        var invoice = BuildParsed(items: items, totals: new ParsedTotals(1800000m, 170000m, 200000m, 1970000m, null));

        var result = _engine.Evaluate(invoice, OutputContext);

        result.Check.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Check.Details!["violations"].Should().Contain("LINE_2_VAT_MISMATCH");
    }

    [Fact]
    public void Multi_Rate_Invoice_With_Wrong_Eight_Percent_Summary_Should_Fail()
    {
        var items = new[]
        {
            Goods(1, 1m, 1000000m, 1000000m, "10%", 100000m),
            Goods(2, 1m, 500000m, 500000m, "8%", 40000m),
            Goods(3, 1m, 300000m, 300000m, "KCT", 0m)
        };
        var invoice = BuildParsed(
            items: items,
            totals: new ParsedTotals(1800000m, 140000m, 0m, 1940000m, null, new[]
            {
                new ParsedVatRateSummary("10%", 1000000m, 100000m),
                new ParsedVatRateSummary("8%", 400000m, 32000m),
                new ParsedVatRateSummary("KCT", 300000m, 0m)
            }));

        var result = _engine.Evaluate(invoice, OutputContext);

        result.Check.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Check.Details!["violations"].Should().Contain("VAT_RATE_SUMMARY_MISMATCH: TSuat 8%");
        result.Check.Details["violations"].Should().NotContain("TSuat 10%");
        result.Check.Details["vatRateSummary"].Should().Be("MISMATCHED");
    }

    [Fact]
    public void Summary_Row_For_Rate_Without_Any_Line_Should_Fail()
    {
        var invoice = BuildParsed(
            items: new[] { Goods(1, 1m, 1000000m, 1000000m, "10%", 100000m) },
            totals: new ParsedTotals(1000000m, 100000m, 0m, 1100000m, null, new[]
            {
                new ParsedVatRateSummary("10%", 1000000m, 100000m),
                new ParsedVatRateSummary("5%", 200000m, 10000m)
            }));

        var result = _engine.Evaluate(invoice, OutputContext);

        result.Check.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Check.Details!["violations"].Should().Contain("TSuat 5%");
    }

    [Fact]
    public void Per_Line_Rounding_Should_Be_Tolerated_Against_Rate_Summary_And_Vat_Total()
    {
        var items = new[]
        {
            Goods(1, 1m, 33335m, 33335m, "8%", 2667m),
            Goods(2, 1m, 33335m, 33335m, "8%", 2667m),
            Goods(3, 1m, 33335m, 33335m, "8%", 2667m),
            Goods(4, 1m, 33335m, 33335m, "8%", 2667m)
        };
        var invoice = BuildParsed(
            items: items,
            totals: new ParsedTotals(133340m, 10667m, 0m, 144007m, null, new[]
            {
                new ParsedVatRateSummary("8 %", 133340m, 10667m)
            }));

        var result = _engine.Evaluate(invoice, OutputContext);

        result.Check.Status.Should().Be(AuditCheckStatus.PASS);
        result.Check.Details!["vatRateSummary"].Should().Be("MATCHED");
    }

    [Fact]
    public void Single_Rate_Summary_Net_Of_Invoice_Level_Discount_Should_Pass()
    {
        var invoice = BuildParsed(
            items: new[] { Goods(1, 10m, 100000m, 1000000m, "10%", null) },
            totals: new ParsedTotals(900000m, 90000m, 100000m, 990000m, null, new[]
            {
                new ParsedVatRateSummary("10%", 900000m, 90000m)
            }));

        var result = _engine.Evaluate(invoice, OutputContext);

        result.Check.Status.Should().Be(AuditCheckStatus.PASS);
        result.Check.Details!["vatRateSummary"].Should().Be("MATCHED");
    }

    [Fact]
    public void Rate_Summary_Should_Be_Skipped_When_Some_Lines_Have_No_Rate()
    {
        var items = new[]
        {
            Goods(1, 1m, 1000000m, 1000000m, "10%", 100000m),
            Goods(2, 1m, 200000m, 200000m, null, null)
        };
        var invoice = BuildParsed(
            items: items,
            totals: new ParsedTotals(1200000m, 100000m, 0m, 1300000m, null, new[]
            {
                new ParsedVatRateSummary("10%", 1000000m, 100000m)
            }));

        var result = _engine.Evaluate(invoice, OutputContext);

        result.Check.Status.Should().Be(AuditCheckStatus.PASS);
        result.Check.Details!["vatRateSummary"].Should().Be("SKIPPED");
        result.Notes.Should().Contain(n => n.StartsWith("VAT_RATE_SUMMARY_SKIPPED"));
    }

    [Fact]
    public void Parser_Should_Read_Every_LTSuat_Row_And_Detect_Wrong_Reduced_Rate()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <HDon>
              <DLHDon Id="VAT-001">
                <TTChung>
                  <KHMSHDon>1</KHMSHDon><KHHDon>C26TVR</KHHDon><SHDon>00000001</SHDon><NLap>2026-11-26</NLap><DVTTe>VND</DVTTe><TGia>1</TGia>
                </TTChung>
                <NDHDon>
                  <NBan><Ten>SELLER</Ten><MST>9900000909</MST></NBan>
                  <NMua><Ten>BUYER</Ten><MST>0312345678</MST></NMua>
                  <DSHHDVu>
                    <HHDVu><TChat>1</TChat><STT>1</STT><THHDVu>Hàng 10%</THHDVu><SLuong>1</SLuong><DGia>1000000</DGia><ThTien>1000000</ThTien><TSuat>10%</TSuat><TThue>100000</TThue></HHDVu>
                    <HHDVu><TChat>1</TChat><STT>2</STT><THHDVu>Hàng 8%</THHDVu><SLuong>1</SLuong><DGia>500000</DGia><ThTien>500000</ThTien><TSuat>8%</TSuat><TThue>40000</TThue></HHDVu>
                  </DSHHDVu>
                  <TToan>
                    <THTTLTSuat>
                      <LTSuat><TSuat>10%</TSuat><ThTien>1000000</ThTien><TThue>100000</TThue></LTSuat>
                      <LTSuat><TSuat>8%</TSuat><ThTien>500000</ThTien><TThue>50000</TThue></LTSuat>
                    </THTTLTSuat>
                    <TgTCThue>1500000</TgTCThue><TgTThue>140000</TgTThue><TTCKTMai>0</TTCKTMai><TgTTTBSo>1640000</TgTTTBSo>
                  </TToan>
                </NDHDon>
              </DLHDon>
            </HDon>
            """;

        var parsed = _parser.Parse(Encoding.UTF8.GetBytes(xml));
        var result = _engine.Evaluate(parsed, OutputContext);

        parsed.Totals.VatRateSummaries.Should().HaveCount(2);
        parsed.Totals.VatRateSummaries![1].VatRate.Should().Be("8%");
        parsed.Totals.VatRateSummaries[1].VatAmount.Should().Be(50000m);
        result.Check.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Check.Details!["violations"].Should().Contain("VAT_RATE_SUMMARY_MISMATCH: TSuat 8%");
    }

    [SampleDataFact(SampleData.VatXml)]
    public void Real_Viettel_Invoice_With_Rate_Summary_Should_Match()
    {
        var xml = SampleData.Read(SampleData.VatXml);
        var parsed = _parser.Parse(xml);
        parsed.Totals.VatRateSummaries.Should().ContainSingle();
        parsed.Totals.VatRateSummaries![0].VatRate.Should().Be("10%");
        parsed.Totals.VatRateSummaries[0].TaxableAmount.Should().Be(Amount(xml, "TgTCThue"));
        parsed.Totals.VatRateSummaries[0].VatAmount.Should().Be(Amount(xml, "TgTThue"));

        var result = _engine.Evaluate(parsed, new MathRuleContext(InvoiceDirection.INPUT, 1m, parsed.Buyer.TaxCode, null));

        result.Check.Details!["vatRateSummary"].Should().Be("MATCHED");
        result.Check.Details.Should().NotContainKey("violations");
    }

    private static decimal Amount(byte[] xml, string element) =>
        decimal.Parse(SampleData.XmlValue(xml, "TToan", element)!, System.Globalization.CultureInfo.InvariantCulture);

    private static ParsedInvoiceItem Goods(int lineNo, decimal quantity, decimal unitPrice, decimal lineTotal, string? vatRate, decimal? vatAmount) =>
        new(lineNo, 1, $"SP{lineNo}", $"Hàng hóa {lineNo}", "Cái", quantity, unitPrice, null, 0m, vatRate, vatAmount, lineTotal);

    private static ParsedInvoice BuildParsed(
        string currency = "VND",
        decimal? exchangeRate = 1m,
        IReadOnlyList<ParsedInvoiceItem>? items = null,
        ParsedTotals? totals = null) =>
        new(
            Version: "2.1.0",
            InvoiceType: "Hóa đơn GTGT",
            TemplateCode: "1",
            SerialCode: "C26TFX",
            InvoiceNumber: "00000001",
            IssueDate: new DateOnly(2026, 11, 25),
            CurrencyCode: currency,
            ExchangeRate: exchangeRate,
            LookupCode: null,
            Mccqt: null,
            QrCodeData: null,
            Seller: new ParsedParty("9900000909", "SELLER", null, null),
            Buyer: new ParsedParty("0312345678", "BUYER", null, null),
            Items: items ?? new[] { Goods(1, 2m, 500m, 1000m, "10%", 100m) },
            Totals: totals ?? new ParsedTotals(1000m, 100m, 0m, 1100m, null),
            RelatedInvoice: null,
            HasSellerSignature: true,
            HasTaxAuthoritySignature: false,
            IsWrappedInTDiep: false,
            ParseWarnings: Array.Empty<string>());
}
