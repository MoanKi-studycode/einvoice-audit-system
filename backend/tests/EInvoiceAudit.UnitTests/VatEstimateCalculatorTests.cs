using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Features.TaxRisk;
using EInvoiceAudit.Application.Features.VatEstimate;
using EInvoiceAudit.Domain.Enums;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class VatEstimateCalculatorTests
{
    private static readonly RiskSettings Risk = new();
    private static int _number;

    [Theory]
    [InlineData(4_999_999, VatEstimateGroup.ELIGIBLE)]
    [InlineData(5_000_000, VatEstimateGroup.PENDING)]
    public void Threshold_Should_Decide_Whether_A_Voucher_Is_Needed(int amount, VatEstimateGroup expected)
    {
        var result = Calculate(Input(amount));

        result.Invoices.Single().Group.Should().Be(expected);
    }

    [Fact]
    public void Changing_The_Threshold_Should_Change_The_Result()
    {
        var invoices = new[] { Input(6_000_000) };

        VatEstimateCalculator.Calculate(invoices, Risk with { CashlessThresholdVnd = 6_000_001m }, VatMethod.DEDUCTION, 0m)
            .Invoices.Single().Group.Should().Be(VatEstimateGroup.ELIGIBLE);
        VatEstimateCalculator.Calculate(invoices, Risk with { CashlessThresholdVnd = 6_000_000m }, VatMethod.DEDUCTION, 0m)
            .Invoices.Single().Group.Should().Be(VatEstimateGroup.PENDING);
    }

    [Theory]
    [InlineData(PaymentConfirmationStatus.UNVERIFIED, "CK", VatEstimateGroup.PENDING)]
    [InlineData(PaymentConfirmationStatus.CONFIRMED_NON_CASH, "TM", VatEstimateGroup.CONFIRMED)]
    [InlineData(PaymentConfirmationStatus.CONFIRMED_CASH, "CK", VatEstimateGroup.EXCLUDED)]
    public void Invoice_Over_The_Threshold_Should_Follow_The_Accountant_Confirmation(
        PaymentConfirmationStatus confirmation,
        string declared,
        VatEstimateGroup expected)
    {
        var result = Calculate(Input(11_000_000, vat: 1_000_000, method: declared, confirmation: confirmation));

        var invoice = result.Invoices.Single();
        invoice.Group.Should().Be(expected);
        invoice.Reason.Should().Be(confirmation == PaymentConfirmationStatus.CONFIRMED_CASH ? VatEstimateReason.CASH_CONFIRMED : VatEstimateReason.SINGLE_OVER_THRESHOLD);
    }

    [Fact]
    public void Cash_Below_The_Threshold_Should_Stay_Eligible()
    {
        Calculate(Input(2_000_000, method: "TM", confirmation: PaymentConfirmationStatus.CONFIRMED_CASH))
            .Invoices.Single().Group.Should().Be(VatEstimateGroup.ELIGIBLE);
    }

    [Fact]
    public void Same_Day_Group_Should_Be_Judged_Per_Invoice()
    {
        var first = Input(3_000_000, vat: 272_727, confirmation: PaymentConfirmationStatus.CONFIRMED_NON_CASH);
        var second = Input(3_000_000, vat: 272_727);
        var otherSeller = Input(3_000_000, vat: 272_727, seller: "0100000002");

        var result = Calculate(first, second, otherSeller);

        Group(result, first).Should().Be((VatEstimateGroup.CONFIRMED, VatEstimateReason.SAME_DAY_GROUP));
        Group(result, second).Should().Be((VatEstimateGroup.PENDING, VatEstimateReason.SAME_DAY_GROUP));
        Group(result, otherSeller).Should().Be((VatEstimateGroup.ELIGIBLE, VatEstimateReason.BELOW_THRESHOLD));
    }

    [Fact]
    public void Same_Day_Groups_Should_Match_The_Radar()
    {
        var invoices = new[]
        {
            Input(3_000_000, method: "TM"),
            Input(2_500_000, method: "TM/CK"),
            Input(1_000_000, seller: "0100000003"),
            Input(4_000_000, seller: "0100000003"),
            Input(2_000_000, seller: "0100000004"),
            Input(2_000_000, seller: "0100000004", issued: "2026-03-05"),
            Input(4_000_000, seller: "0100000005"),
            Input(-1_000_000, seller: "0100000005"),
            Input(2_000_000, seller: "0100000005")
        };

        var result = Calculate(invoices);

        var estimateGroups = result.Invoices
            .Where(i => i.Reason == VatEstimateReason.SAME_DAY_GROUP)
            .Select(i => i.Invoice.Id)
            .OrderBy(id => id)
            .ToList();
        var radarGroups = TaxRiskRules.FindSameDaySplits(invoices.Select(i => i.ToRiskInvoice()), Risk)
            .SelectMany(f => f.Invoices.Select(i => i.Id))
            .OrderBy(id => id)
            .ToList();
        estimateGroups.Should().Equal(radarGroups);
        estimateGroups.Should().HaveCount(7);
    }

    [Fact]
    public void Each_Invoice_Should_Land_In_Exactly_One_Group_And_The_Totals_Should_Add_Up()
    {
        var invoices = new[]
        {
            Output(10_000_000),
            Output(-1_000_000, vat: -100_000),
            Output(5_000_000, status: AuditStatus.INVALID),
            Output(5_000_000, status: AuditStatus.PENDING_XML),
            Input(2_000_000, vat: 200_000),
            Input(6_000_000, vat: 600_000, confirmation: PaymentConfirmationStatus.CONFIRMED_NON_CASH),
            Input(7_000_000, vat: 700_000),
            Input(8_000_000, vat: 800_000, confirmation: PaymentConfirmationStatus.CONFIRMED_CASH),
            Input(1_000_000, vat: 100_000, status: AuditStatus.INVALID),
            Input(1_000_000, vat: 100_000, status: AuditStatus.MANUAL_REVIEW),
            Input(1_000_000, vat: 100_000, status: AuditStatus.WARNING),
            Input(9_000_000, vat: 900_000, issued: "2025-06-30"),
            Input(null, vat: null)
        };

        var result = Calculate(invoices);

        result.Invoices.Should().HaveCount(invoices.Length);
        result.Invoices.Select(i => i.Invoice.Id).Should().OnlyHaveUniqueItems();
        result.Groups.Sum(g => g.Count).Should().Be(invoices.Length);
        result.Groups.Sum(g => g.VatVnd).Should().Be(invoices.Sum(i => i.TotalVatVnd ?? 0m));
        Totals(result, VatEstimateGroup.OUTPUT).Should().Be((2, 900_000m));
        Totals(result, VatEstimateGroup.OUTPUT_EXCLUDED).Should().Be((1, 500_000m));
        Totals(result, VatEstimateGroup.ELIGIBLE).Should().Be((2, 300_000m));
        Totals(result, VatEstimateGroup.CONFIRMED).Should().Be((1, 600_000m));
        Totals(result, VatEstimateGroup.PENDING).Should().Be((1, 700_000m));
        Totals(result, VatEstimateGroup.EXCLUDED).Should().Be((2, 900_000m));
        Totals(result, VatEstimateGroup.UNEVALUATED).Should().Be((4, 1_500_000m));
        result.WarningInvoiceCount.Should().Be(1);
        result.Invoices.Where(i => i.Group == VatEstimateGroup.UNEVALUATED).Select(i => i.Reason).Should()
            .BeEquivalentTo(new[] { VatEstimateReason.PENDING_XML, VatEstimateReason.MANUAL_REVIEW, VatEstimateReason.BEFORE_DECREE_181, VatEstimateReason.AMOUNT_NOT_CONVERTED });
    }

    [Theory]
    [InlineData(1_000_000, 0, 300_000, 0, 400_000)]
    [InlineData(1_000_000, 400_000, 0, 100_000, 800_000)]
    [InlineData(300_000, 0, 0, 400_000, 1_100_000)]
    public void Formula_Should_Give_Payable_Or_Credit_And_A_What_If_Scenario(
        int outputVat,
        int carried,
        int expectedPayable,
        int expectedCredit,
        int expectedScenarioCredit)
    {
        var invoices = new[]
        {
            Output(outputVat * 10m, vat: outputVat),
            Input(2_000_000, vat: 200_000),
            Input(6_000_000, vat: 500_000, confirmation: PaymentConfirmationStatus.CONFIRMED_NON_CASH),
            Input(7_000_000, vat: 700_000)
        };

        var result = VatEstimateCalculator.Calculate(invoices, Risk, VatMethod.DEDUCTION, carried);

        result.Applicable.Should().BeTrue();
        result.DifferenceVnd.Should().Be(outputVat - 700_000m - carried);
        result.PayableVnd.Should().Be(expectedPayable);
        result.CreditCarriedForwardVnd.Should().Be(expectedCredit);
        result.ScenarioDifferenceVnd.Should().Be(outputVat - 1_400_000m - carried);
        result.ScenarioCreditCarriedForwardVnd.Should().Be(expectedScenarioCredit);
    }

    [Fact]
    public void Zero_Difference_Should_Be_Neither_Payable_Nor_Credit()
    {
        var result = Calculate(Output(2_000_000, vat: 200_000), Input(2_000_000, vat: 200_000));

        result.DifferenceVnd.Should().Be(0m);
        result.PayableVnd.Should().Be(0m);
        result.CreditCarriedForwardVnd.Should().Be(0m);
    }

    [Fact]
    public void Direct_Method_Should_Not_Produce_Deduction_Figures()
    {
        var result = VatEstimateCalculator.Calculate(new[] { Output(10_000_000), Input(2_000_000, vat: 200_000) }, Risk, VatMethod.DIRECT, 0m);

        result.Applicable.Should().BeFalse();
        result.DifferenceVnd.Should().BeNull();
        result.PayableVnd.Should().BeNull();
        result.CreditCarriedForwardVnd.Should().BeNull();
        result.DeductibleVatVnd.Should().BeNull();
    }

    [Theory]
    [InlineData(VatPeriodType.MONTH, 2, 2028, "2028-02-01", "2028-02-29")]
    [InlineData(VatPeriodType.MONTH, 12, 2026, "2026-12-01", "2026-12-31")]
    [InlineData(VatPeriodType.QUARTER, 1, 2026, "2026-01-01", "2026-03-31")]
    [InlineData(VatPeriodType.QUARTER, 4, 2026, "2026-10-01", "2026-12-31")]
    [InlineData(VatPeriodType.YEAR, null, 2026, "2026-01-01", "2026-12-31")]
    public void Period_Should_Cover_Whole_Calendar_Units(VatPeriodType type, int? period, int year, string from, string to)
    {
        VatEstimatePeriod.Resolve(year, type, period).Should().Be((DateOnly.Parse(from), DateOnly.Parse(to)));
    }

    [Fact]
    public void Three_Months_Should_Add_Up_To_The_Quarter()
    {
        var invoices = new[]
        {
            Output(10_000_000, issued: "2026-04-10"),
            Output(20_000_000, issued: "2026-05-31"),
            Input(2_000_000, vat: 200_000, issued: "2026-06-30"),
            Input(7_000_000, vat: 700_000, issued: "2026-06-01")
        };

        decimal Payable(VatPeriodType type, int period)
        {
            var (from, to) = VatEstimatePeriod.Resolve(2026, type, period);
            return VatEstimateCalculator.Calculate(invoices.Where(i => i.IssueDate >= from && i.IssueDate <= to).ToList(), Risk, VatMethod.DEDUCTION, 0m)
                .DifferenceVnd!.Value;
        }

        (Payable(VatPeriodType.MONTH, 4) + Payable(VatPeriodType.MONTH, 5) + Payable(VatPeriodType.MONTH, 6))
            .Should().Be(Payable(VatPeriodType.QUARTER, 2));
    }

    [Fact]
    public void Radar_Should_Drop_The_Cash_Warning_Once_A_Transfer_Is_Confirmed()
    {
        var confirmed = Input(9_000_000, method: "TM", confirmation: PaymentConfirmationStatus.CONFIRMED_NON_CASH).ToRiskInvoice();
        var unconfirmed = Input(9_000_000, method: "TM").ToRiskInvoice();

        TaxRiskRules.FindCashlessRisks(new[] { confirmed, unconfirmed }, Risk).Select(f => f.Invoices[0].Id).Should().Equal(unconfirmed.Id);
    }

    [Fact]
    public void Radar_Should_Raise_A_High_Warning_When_Cash_Is_Confirmed_Despite_A_Transfer_Declaration()
    {
        var invoice = Input(9_000_000, method: "CK", confirmation: PaymentConfirmationStatus.CONFIRMED_CASH).ToRiskInvoice();

        TaxRiskRules.FindCashlessRisks(new[] { invoice }, Risk).Should().ContainSingle().Which.Severity.Should().Be(RiskSeverity.HIGH);
    }

    [Fact]
    public void Radar_Should_List_Only_Unconfirmed_Invoices_Of_A_Same_Day_Group()
    {
        var first = Input(3_000_000, method: "TM", confirmation: PaymentConfirmationStatus.CONFIRMED_NON_CASH).ToRiskInvoice();
        var second = Input(3_000_000, method: "TM").ToRiskInvoice();

        TaxRiskRules.FindSameDaySplits(new[] { first, second }, Risk).Should().ContainSingle()
            .Which.Invoices.Select(i => i.Id).Should().Equal(second.Id);

        var allConfirmed = new[] { first, second with { PaymentConfirmation = PaymentConfirmationStatus.CONFIRMED_NON_CASH } };
        TaxRiskRules.FindSameDaySplits(allConfirmed, Risk).Should().BeEmpty();
    }

    private static VatEstimateResult Calculate(params VatEstimateInvoice[] invoices) =>
        VatEstimateCalculator.Calculate(invoices, Risk, VatMethod.DEDUCTION, 0m);

    private static (VatEstimateGroup, VatEstimateReason) Group(VatEstimateResult result, VatEstimateInvoice invoice)
    {
        var classified = result.Invoices.Single(i => i.Invoice.Id == invoice.Id);
        return (classified.Group, classified.Reason);
    }

    private static (int, decimal) Totals(VatEstimateResult result, VatEstimateGroup group)
    {
        var summary = result.Groups.Single(g => g.Group == group);
        return (summary.Count, summary.VatVnd);
    }

    private static VatEstimateInvoice Output(decimal amount, decimal? vat = null, AuditStatus status = AuditStatus.VERIFIED, string issued = "2026-03-04") =>
        Create(InvoiceDirection.OUTPUT, amount, vat ?? amount / 10m, "CK", "0100000001", issued, status, PaymentConfirmationStatus.UNVERIFIED);

    private static VatEstimateInvoice Input(
        decimal? amount,
        decimal? vat = 100_000,
        string? method = "CK",
        string seller = "0100000001",
        string issued = "2026-03-04",
        AuditStatus status = AuditStatus.VERIFIED,
        PaymentConfirmationStatus confirmation = PaymentConfirmationStatus.UNVERIFIED) =>
        Create(InvoiceDirection.INPUT, amount, vat, method, seller, issued, status, confirmation);

    private static VatEstimateInvoice Create(
        InvoiceDirection direction,
        decimal? amount,
        decimal? vat,
        string? method,
        string seller,
        string issued,
        AuditStatus status,
        PaymentConfirmationStatus confirmation) =>
        new(
            Id: Guid.NewGuid(),
            Direction: direction,
            TemplateCode: "1",
            SerialCode: "C26TAA",
            InvoiceNumber: (++_number).ToString("D8"),
            IssueDate: DateOnly.Parse(issued),
            PaymentMethod: method,
            SellerTaxCode: seller,
            SellerName: "Người bán giả lập",
            BuyerTaxCode: "0109999999",
            BuyerName: "Người mua giả lập",
            TotalAmountVnd: amount,
            TotalVatVnd: vat,
            LifecycleStatus: LifecycleStatus.ORIGINAL,
            AuditStatus: status,
            PaymentConfirmation: confirmation);
}
