using System.Text;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.XmlAudit;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class ForeignCurrencyConversionTests
{
    private static readonly MathRuleContext OutputContext = new(InvoiceDirection.OUTPUT, 1m, "0100109106", null);

    private readonly MathRuleEngine _engine = new();
    private readonly XmlInvoiceParser _parser = new();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("vnd")]
    [InlineData("VNĐ")]
    public void Domestic_Or_Empty_Currency_Should_Use_Rate_One(string? currencyCode)
    {
        VndCurrencyConverter.NormalizeCurrencyCode(currencyCode).Should().Be("VND");
        VndCurrencyConverter.ResolveEffectiveRate(currencyCode, null).Should().Be(1m);
        VndCurrencyConverter.ResolveEffectiveRate(currencyCode, 0m).Should().Be(1m);
        VndCurrencyConverter.ToVnd(1_234_567m, currencyCode, null).Should().Be(1_234_567m);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-25400)]
    public void Foreign_Currency_Without_Positive_Rate_Should_Not_Be_Converted(int? declaredRate)
    {
        decimal? rate = declaredRate;

        VndCurrencyConverter.ResolveEffectiveRate("usd", rate).Should().BeNull();
        VndCurrencyConverter.ToVnd(1000m, "usd", rate).Should().BeNull();
    }

    [Fact]
    public void Foreign_Currency_Should_Be_Converted_With_Rate_And_Rounded_Away_From_Zero()
    {
        VndCurrencyConverter.ToVnd(1000m, "USD", 25400m).Should().Be(25_400_000m);
        VndCurrencyConverter.ToVnd(10.05m, "USD", 25_401.5m).Should().Be(255_285m);
        VndCurrencyConverter.ToVnd(0.01m, "JPY", 166.5m).Should().Be(2m);
    }

    [Fact]
    public void Invoice_Should_Keep_Original_Amounts_And_Store_Vnd_Totals()
    {
        var usd = new Invoice
        {
            CurrencyCode = " usd ",
            ExchangeRate = 25400m,
            TotalBeforeTax = 1000m,
            TotalDiscount = 50m,
            TotalVat = 95m,
            TotalAmount = 1045m
        };
        usd.RecalculateVndTotals();

        usd.CurrencyCode.Should().Be("USD");
        usd.TotalAmount.Should().Be(1045m);
        usd.TotalBeforeTaxVnd.Should().Be(25_400_000m);
        usd.TotalDiscountVnd.Should().Be(1_270_000m);
        usd.TotalVatVnd.Should().Be(2_413_000m);
        usd.TotalAmountVnd.Should().Be(26_543_000m);
        usd.HasVndConversion.Should().BeTrue();

        var eurWithoutRate = new Invoice { CurrencyCode = "EUR", ExchangeRate = null, TotalAmount = 500m };
        eurWithoutRate.RecalculateVndTotals();

        eurWithoutRate.TotalAmountVnd.Should().BeNull();
        eurWithoutRate.HasVndConversion.Should().BeFalse();
    }

    [Fact]
    public void Parser_Should_Read_Foreign_Currency_And_Exchange_Rate()
    {
        var invoice = _parser.Parse(Encoding.UTF8.GetBytes(BuildXml(currency: "usd", rateElement: "<TGia>25400</TGia>")));

        invoice.CurrencyCode.Should().Be("USD");
        invoice.ExchangeRate.Should().Be(25400m);
    }

    [Fact]
    public void Parser_Should_Leave_Missing_Rate_Empty_Instead_Of_Defaulting_To_One()
    {
        var invoice = _parser.Parse(Encoding.UTF8.GetBytes(BuildXml(currency: "USD", rateElement: string.Empty)));

        invoice.CurrencyCode.Should().Be("USD");
        invoice.ExchangeRate.Should().BeNull();
    }

    [Fact]
    public void Math_Should_Pass_Usd_Invoice_With_Rate_And_Report_Converted_Total()
    {
        var invoice = BuildParsed(currency: "USD", exchangeRate: 25400m);

        var result = _engine.Evaluate(invoice, OutputContext);

        result.Check.Status.Should().Be(AuditCheckStatus.PASS);
        result.Check.Details!["currencyCode"].Should().Be("USD");
        result.Check.Details["exchangeRate"].Should().Be("25400");
        result.Check.Details["totalAmountVnd"].Should().Be("27940000");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void Math_Should_Warn_When_Foreign_Invoice_Has_No_Valid_Exchange_Rate(int? declaredRate)
    {
        var invoice = BuildParsed(currency: "USD", exchangeRate: declaredRate);

        var result = _engine.Evaluate(invoice, OutputContext);

        result.Check.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Check.Details!["errorCode"].Should().Be("EXCHANGE_RATE_MISSING");
        result.Check.Details["totalAmountVnd"].Should().BeNull();
    }

    [Fact]
    public void Math_Should_Not_Warn_For_Vnd_Invoice_Without_TGia()
    {
        var result = _engine.Evaluate(BuildParsed(currency: "VND", exchangeRate: null), OutputContext);

        result.Check.Status.Should().Be(AuditCheckStatus.PASS);
    }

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
            Seller: new ParsedParty("0100109106", "SELLER", null, null),
            Buyer: new ParsedParty("0312345678", "BUYER", null, null),
            Items: items ?? new[] { Goods(1, 2m, 500m, 1000m, "10%", 100m) },
            Totals: totals ?? new ParsedTotals(1000m, 100m, 0m, 1100m, null),
            RelatedInvoice: null,
            HasSellerSignature: true,
            HasTaxAuthoritySignature: false,
            IsWrappedInTDiep: false,
            ParseWarnings: Array.Empty<string>());

    private static string BuildXml(string currency, string rateElement) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <HDon>
          <DLHDon Id="FX-001">
            <TTChung>
              <PBan>2.1.0</PBan>
              <THDon>Hóa đơn giá trị gia tăng</THDon>
              <KHMSHDon>1</KHMSHDon>
              <KHHDon>C26TFX</KHHDon>
              <SHDon>00000001</SHDon>
              <NLap>2026-11-26</NLap>
              <DVTTe>{currency}</DVTTe>
              {rateElement}
            </TTChung>
            <NDHDon>
              <NBan><Ten>CÔNG TY ABC</Ten><MST>0312345678</MST></NBan>
              <NMua><Ten>FOREIGN BUYER</Ten></NMua>
              <DSHHDVu>
                <HHDVu><TChat>1</TChat><STT>1</STT><THHDVu>Dịch vụ tư vấn</THHDVu><SLuong>2</SLuong><DGia>500</DGia><ThTien>1000</ThTien><TSuat>10%</TSuat><TThue>100</TThue></HHDVu>
              </DSHHDVu>
              <TToan>
                <THTTLTSuat><LTSuat><TSuat>10%</TSuat><ThTien>1000</ThTien><TThue>100</TThue></LTSuat></THTTLTSuat>
                <TgTCThue>1000</TgTCThue><TgTThue>100</TgTThue><TTCKTMai>0</TTCKTMai><TgTTTBSo>1100</TgTTTBSo>
              </TToan>
            </NDHDon>
          </DLHDon>
        </HDon>
        """;
}
