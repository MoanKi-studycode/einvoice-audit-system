using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.XmlAudit;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class MathRuleEngineTests
{
    private readonly MathRuleEngine _engine = new();

    private static ParsedInvoice BuildInvoice(
        decimal qty = 2m,
        decimal unitPrice = 500000m,
        decimal discount = 0m,
        decimal lineTotal = 1000000m,
        string? vatRate = "10%",
        decimal? itemVat = 100000m,
        decimal? totalBeforeTax = 1000000m,
        decimal? totalVat = 100000m,
        decimal? totalDiscount = 0m,
        decimal? totalAmount = 1100000m,
        string? sellerTaxCode = "0100109106",
        string? buyerTaxCode = "0312345678",
        IReadOnlyList<ParsedInvoiceItem>? items = null,
        ParsedRelatedInvoice? related = null) =>
        new(
            Version: "2.1.0",
            InvoiceType: "Hóa đơn GTGT",
            TemplateCode: "1",
            SerialCode: "C26TAA",
            InvoiceNumber: "00000100",
            IssueDate: new DateOnly(2026, 11, 25),
            CurrencyCode: "VND",
            ExchangeRate: 1m,
            LookupCode: "TXN-1",
            Mccqt: "001234567890",
            QrCodeData: null,
            Seller: new ParsedParty(sellerTaxCode, "SELLER CO", null, null),
            Buyer: new ParsedParty(buyerTaxCode, "BUYER CO", null, null),
            Items: items ?? new[]
            {
                new ParsedInvoiceItem(1, 1, "SP1", "Dịch vụ phần mềm", "Gói", qty, unitPrice, null, discount, vatRate, itemVat, lineTotal)
            },
            Totals: new ParsedTotals(totalBeforeTax, totalVat, totalDiscount, totalAmount, null),
            RelatedInvoice: related,
            HasSellerSignature: true,
            HasTaxAuthoritySignature: true,
            IsWrappedInTDiep: false,
            ParseWarnings: Array.Empty<string>());

    [Fact]
    public void Evaluate_Valid_Invoice_Within_Tolerance_Should_Pass()
    {
        var invoice = BuildInvoice(totalAmount: 1100001m); // 1 VND rounding diff <= tolerance 1
        var context = new MathRuleContext(InvoiceDirection.INPUT, 1m, "0312345678", null);

        var result = _engine.Evaluate(invoice, context);

        result.Check.Status.Should().Be(AuditCheckStatus.PASS);
    }

    [Fact]
    public void Evaluate_Line_Item_Discrepancy_Should_Fail()
    {
        var invoice = BuildInvoice(qty: 2m, unitPrice: 500000m, lineTotal: 950000m, totalBeforeTax: 950000m, totalVat: 95000m, itemVat: 95000m, totalAmount: 1045000m);
        var context = new MathRuleContext(InvoiceDirection.OUTPUT, 1m, "0100109106", null);

        var result = _engine.Evaluate(invoice, context);

        result.Check.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Check.Message.Should().Contain("LINE_1_AMOUNT_MISMATCH");
    }

    [Fact]
    public void Evaluate_Total_Amount_Discrepancy_Exceeding_Tolerance_Should_Fail()
    {
        var invoice = BuildInvoice(totalAmount: 1100005m);
        var context = new MathRuleContext(InvoiceDirection.OUTPUT, 1m, "0100109106", null);

        var result = _engine.Evaluate(invoice, context);

        result.Check.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Check.Message.Should().Contain("TOTAL_AMOUNT_MISMATCH");
    }

    [Fact]
    public void Evaluate_Input_Invoice_With_Wrong_Buyer_TaxCode_Should_Warn_But_Legacy_TaxCode_Should_Pass()
    {
        var invoice = BuildInvoice(buyerTaxCode: "4201400541");

        var mismatch = _engine.Evaluate(invoice, new MathRuleContext(InvoiceDirection.INPUT, 1m, "056169000243", null));
        mismatch.Check.Status.Should().Be(AuditCheckStatus.WARNING);
        mismatch.Check.Message.Should().Contain("BUYER_TAX_CODE_MISMATCH");

        var legacyMatch = _engine.Evaluate(invoice, new MathRuleContext(InvoiceDirection.INPUT, 1m, "056169000243", "4201400541"));
        legacyMatch.Check.Status.Should().Be(AuditCheckStatus.PASS);
    }

    [Fact]
    public void Evaluate_Replacement_And_Adjustment_Invoices_Should_Produce_Lifecycle_Directives()
    {
        var replacementInvoice = BuildInvoice(
            related: new ParsedRelatedInvoice(1, "1", "1", "C26TAA", "00000099", new DateOnly(2026, 11, 10), "Thay thế"));
        var repResult = _engine.Evaluate(replacementInvoice, new MathRuleContext(InvoiceDirection.OUTPUT, 1m, null, null));

        repResult.Check.Status.Should().Be(AuditCheckStatus.PASS);
        repResult.RelatedInvoiceDirective.Should().NotBeNull();
        repResult.RelatedInvoiceDirective!.IsReplacement.Should().BeTrue();
        repResult.RelatedInvoiceDirective.OriginalTargetStatus.Should().Be(LifecycleStatus.REPLACED);
        repResult.RelatedInvoiceDirective.OriginalInvoiceKey.InvoiceNumber.Should().Be("00000099");

        var adjustmentInvoice = BuildInvoice(
            related: new ParsedRelatedInvoice(2, "1", "1", "C26TAA", "00000098", new DateOnly(2026, 11, 10), "Điều chỉnh"));
        var adjResult = _engine.Evaluate(adjustmentInvoice, new MathRuleContext(InvoiceDirection.OUTPUT, 1m, null, null));

        adjResult.RelatedInvoiceDirective.Should().NotBeNull();
        adjResult.RelatedInvoiceDirective!.IsReplacement.Should().BeFalse();
        adjResult.RelatedInvoiceDirective.OriginalTargetStatus.Should().Be(LifecycleStatus.ADJUSTED);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(null)]
    public void Evaluate_Discount_Line_TChat3_When_TotalDiscount_Is_Zero_Or_Null_Should_Use_DiscountLinesSum(int? declaredTotalDiscount)
    {
        var items = new[]
        {
            new ParsedInvoiceItem(1, 1, "SP1", "Hàng hóa A", "Cái", 2m, 500000m, null, 0m, "10%", 100000m, 1000000m),
            new ParsedInvoiceItem(2, 3, "CK1", "Chiết khấu thương mại", null, null, null, null, null, "10%", null, -100000m)
        };

        var invoice = BuildInvoice(
            items: items,
            totalBeforeTax: 900000m,
            totalVat: 100000m,
            totalDiscount: declaredTotalDiscount.HasValue ? declaredTotalDiscount.Value : null,
            totalAmount: 1000000m);

        var context = new MathRuleContext(InvoiceDirection.INPUT, 1m, "0312345678", null);

        var result = _engine.Evaluate(invoice, context);

        result.Check.Status.Should().Be(AuditCheckStatus.PASS);
        result.Check.Details.Should().ContainKey("totalDiscount");
        result.Check.Details!["totalDiscount"].Should().Be("100000");
    }

    [Fact]
    public void Evaluate_Free_Promotion_Item_TChat2_With_Reference_UnitPrice_And_Zero_LineTotal_Should_Pass()
    {
        var items = new[]
        {
            new ParsedInvoiceItem(1, 1, "SP1", "Hàng bán chính", "Cái", 2m, 500000m, null, 0m, "10%", 100000m, 1000000m),
            new ParsedInvoiceItem(2, 2, "KM1", "Hàng khuyến mại không thu tiền", "Cái", 1m, 150000m, null, 0m, "0%", 0m, 0m)
        };

        var invoice = BuildInvoice(
            items: items,
            totalBeforeTax: 1000000m,
            totalVat: 100000m,
            totalDiscount: 0m,
            totalAmount: 1100000m);

        var context = new MathRuleContext(InvoiceDirection.INPUT, 1m, "0312345678", null);

        var result = _engine.Evaluate(invoice, context);

        result.Check.Status.Should().Be(AuditCheckStatus.PASS);
    }

    [Fact]
    public void Evaluate_Promotion_Item_TChat2_With_NonZero_Mismatched_LineTotal_Should_Still_Fail()
    {
        var items = new[]
        {
            new ParsedInvoiceItem(1, 2, "KM1", "Hàng khuyến mại sai thành tiền", "Cái", 2m, 100000m, null, 0m, "10%", 15000m, 150000m)
        };

        var invoice = BuildInvoice(
            items: items,
            totalBeforeTax: 150000m,
            totalVat: 15000m,
            totalDiscount: 0m,
            totalAmount: 165000m);

        var context = new MathRuleContext(InvoiceDirection.INPUT, 1m, "0312345678", null);

        var result = _engine.Evaluate(invoice, context);

        result.Check.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Check.Message.Should().Contain("LINE_1_AMOUNT_MISMATCH");
    }

    [Fact]
    public void Evaluate_Output_Invoice_With_Wrong_Seller_TaxCode_Should_Warn_But_Company_Or_Legacy_TaxCode_Should_Pass()
    {
        var invoice = BuildInvoice(sellerTaxCode: "4201400541");

        var mismatch = _engine.Evaluate(invoice, new MathRuleContext(InvoiceDirection.OUTPUT, 1m, "056169000243", null));
        mismatch.Check.Status.Should().Be(AuditCheckStatus.WARNING);
        mismatch.Check.Message.Should().Contain("SELLER_TAX_CODE_MISMATCH");
        mismatch.Check.Details!["errorCode"].Should().Be("SELLER_TAX_CODE_MISMATCH");

        var directMatch = _engine.Evaluate(invoice, new MathRuleContext(InvoiceDirection.OUTPUT, 1m, "4201400541", null));
        directMatch.Check.Status.Should().Be(AuditCheckStatus.PASS);

        var branchMatch = _engine.Evaluate(
            BuildInvoice(sellerTaxCode: "4201400541-001"),
            new MathRuleContext(InvoiceDirection.OUTPUT, 1m, "4201400541", null));
        branchMatch.Check.Status.Should().Be(AuditCheckStatus.PASS);

        var legacyMatch = _engine.Evaluate(invoice, new MathRuleContext(InvoiceDirection.OUTPUT, 1m, "056169000243", "4201400541"));
        legacyMatch.Check.Status.Should().Be(AuditCheckStatus.PASS);
    }

    [Fact]
    public void Evaluate_Output_Invoice_With_Missing_Seller_TaxCode_Should_Warn()
    {
        var invoice = BuildInvoice(sellerTaxCode: null);
        var context = new MathRuleContext(InvoiceDirection.OUTPUT, 1m, "056169000243", null);

        var result = _engine.Evaluate(invoice, context);

        result.Check.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Check.Message.Should().Contain("SELLER_TAX_CODE_MISSING");
        result.Check.Details!["errorCode"].Should().Be("SELLER_TAX_CODE_MISSING");
    }
}
