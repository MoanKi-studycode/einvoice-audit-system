using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Features.TaxRisk;
using EInvoiceAudit.Domain.Enums;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class TaxRiskRulesTests
{
    private static readonly RiskSettings Settings = new();
    private static int _number;

    [Theory]
    [InlineData(4_999_999, "TM", null)]
    [InlineData(5_000_000, "TM", RiskSeverity.HIGH)]
    [InlineData(5_000_000, "Tiền mặt", RiskSeverity.HIGH)]
    [InlineData(5_000_000, "TM/CK", RiskSeverity.INFO)]
    [InlineData(5_000_000, null, RiskSeverity.INFO)]
    [InlineData(5_000_000, "CK", null)]
    public void Cashless_Rule_Should_Follow_Threshold_And_Payment_Method(int amount, string? method, RiskSeverity? expected)
    {
        var findings = TaxRiskRules.FindCashlessRisks(new[] { Invoice(amount: amount, method: method) }, Settings);

        findings.Select(f => (RiskSeverity?)f.Severity).Should().Equal(expected is null ? Array.Empty<RiskSeverity?>() : new[] { expected });
        findings.Where(f => f.Rule != RiskRule.TAX_CASHLESS_SINGLE).Should().BeEmpty();
    }

    [Fact]
    public void Cashless_Rule_Should_Use_The_Configured_Threshold()
    {
        var invoice = Invoice(amount: 6_000_000, method: "TM");

        TaxRiskRules.FindCashlessRisks(new[] { invoice }, Settings with { CashlessThresholdVnd = 6_000_001m }).Should().BeEmpty();
        TaxRiskRules.FindCashlessRisks(new[] { invoice }, Settings with { CashlessThresholdVnd = 6_000_000m }).Should().ContainSingle();
    }

    [Fact]
    public void Cashless_Rules_Should_Ignore_Output_And_Invoices_Before_The_Effective_Date()
    {
        var invoices = new[]
        {
            Invoice(amount: 9_000_000, method: "TM", direction: InvoiceDirection.OUTPUT),
            Invoice(amount: 9_000_000, method: "TM", issued: "2025-06-30"),
            Invoice(amount: 3_000_000, method: "TM", issued: "2025-06-30"),
            Invoice(amount: 3_000_000, method: "TM", issued: "2025-06-30"),
            Invoice(amount: 3_000_000, method: "TM", direction: InvoiceDirection.OUTPUT),
            Invoice(amount: 3_000_000, method: "TM", direction: InvoiceDirection.OUTPUT)
        };

        TaxRiskRules.FindCashlessRisks(invoices, Settings).Should().BeEmpty();
        TaxRiskRules.FindSameDaySplits(invoices, Settings).Should().BeEmpty();
    }

    [Theory]
    [InlineData("TM", "CK", RiskSeverity.HIGH)]
    [InlineData("TM/CK", "CK", RiskSeverity.MEDIUM)]
    [InlineData(null, "CK", RiskSeverity.MEDIUM)]
    [InlineData("TM/CK", "TM", RiskSeverity.HIGH)]
    [InlineData("CK", "CK", RiskSeverity.INFO)]
    public void Split_Rule_Should_Rank_By_Payment_Method(string? first, string? second, RiskSeverity expected)
    {
        var finding = TaxRiskRules.FindSameDaySplits(
            new[] { Invoice(amount: 2_500_000, method: first), Invoice(amount: 2_500_000, method: second) },
            Settings).Should().ContainSingle().Subject;

        finding.Rule.Should().Be(RiskRule.TAX_SPLIT_INVOICE_DAY);
        finding.Severity.Should().Be(expected);
        finding.Invoices.Should().HaveCount(2);
        finding.Metrics["totalAmountVnd"].Should().Be("5000000");
        finding.Message.Should().Contain("5.000.000 đồng");
    }

    [Fact]
    public void Split_Rule_Should_Not_Merge_Different_Sellers_Days_Or_Large_Invoices()
    {
        TaxRiskRules.FindSameDaySplits(
            new[]
            {
                Invoice(amount: 3_000_000, seller: "0100000001"),
                Invoice(amount: 3_000_000, seller: "0100000002"),
                Invoice(amount: 3_000_000, seller: "0100000001", issued: "2026-03-05"),
                Invoice(amount: 9_000_000, seller: "0100000001")
            },
            Settings).Should().BeEmpty();
    }

    [Fact]
    public void Split_Rule_Should_Normalize_Tax_Codes_And_Net_Negative_Adjustments()
    {
        TaxRiskRules.FindSameDaySplits(
            new[] { Invoice(amount: 3_000_000, seller: "0100000001"), Invoice(amount: 3_000_000, seller: " 0100000001 ") },
            Settings).Should().ContainSingle();
        TaxRiskRules.FindSameDaySplits(
            new[] { Invoice(amount: 3_000_000), Invoice(amount: 3_000_000), Invoice(amount: -2_000_000) },
            Settings).Should().BeEmpty();
        TaxRiskRules.FindSameDaySplits(
            new[] { Invoice(amount: 4_999_999), Invoice(amount: 1) , Invoice(amount: 0) },
            Settings).Single().Invoices.Should().HaveCount(2);
    }

    [Theory]
    [InlineData("2026-03-06", "2026-03-09T16:59:59Z", WorkingWeek.MON_FRI, false)]
    [InlineData("2026-03-06", "2026-03-09T17:00:00Z", WorkingWeek.MON_FRI, true)]
    [InlineData("2026-03-06", "2026-03-09T02:00:00Z", WorkingWeek.MON_SAT, true)]
    [InlineData("2026-03-06", "2026-03-07T02:00:00Z", WorkingWeek.MON_SAT, false)]
    [InlineData("2026-03-04", "2026-03-05T17:30:00Z", WorkingWeek.MON_FRI, true)]
    [InlineData("2026-03-04", "2026-03-04T17:30:00Z", WorkingWeek.MON_FRI, false)]
    [InlineData("2025-05-30", "2025-07-01T02:00:00Z", WorkingWeek.MON_FRI, false)]
    [InlineData("2025-06-02", "2025-07-01T02:00:00Z", WorkingWeek.MON_FRI, true)]
    public void Late_Signing_Should_Use_Vietnam_Dates_And_The_Next_Working_Day(string issued, string signed, WorkingWeek week, bool late)
    {
        var findings = TaxRiskRules.FindLateSignings(
            new[] { Invoice(issued: issued, signed: DateTimeOffset.Parse(signed)) },
            Settings with { WorkingWeek = week });

        findings.Should().HaveCount(late ? 1 : 0);
    }

    [Fact]
    public void Late_Signing_Should_Respect_Holidays_And_Skip_Unknown_Signing_Time()
    {
        var invoice = Invoice(issued: "2026-04-29", signed: DateTimeOffset.Parse("2026-05-04T02:00:00Z"));
        var holidays = new[] { new DateOnly(2026, 4, 30), new DateOnly(2026, 5, 1) };

        var late = TaxRiskRules.FindLateSignings(new[] { invoice }, Settings).Should().ContainSingle().Subject;
        late.Metrics["signingDeadline"].Should().Be("2026-04-30");
        late.Metrics["signedDate"].Should().Be("2026-05-04");
        late.Message.Should().Contain("bảng tổng hợp");
        TaxRiskRules.FindLateSignings(new[] { invoice }, Settings with { PublicHolidays = holidays }).Should().BeEmpty();
        TaxRiskRules.FindLateSignings(new[] { Invoice(signed: null) }, Settings).Should().BeEmpty();
    }

    [Theory]
    [InlineData("2025-05-31", false)]
    [InlineData("2025-06-01", true)]
    public void Cancelled_Rule_Should_Start_With_Decree_70(string issued, bool expected)
    {
        var findings = TaxRiskRules.FindCancelled(new[] { Invoice(issued: issued) with { CancelledSource = CancelledSource.GDT_RECONCILIATION } });

        findings.Should().HaveCount(expected ? 1 : 0);
        findings.Where(f => f.Severity != RiskSeverity.MEDIUM || f.Metrics["cancelledSource"] != "GDT_RECONCILIATION").Should().BeEmpty();
        TaxRiskRules.FindCancelled(new[] { Invoice() }).Should().BeEmpty();
    }

    [Theory]
    [InlineData(RiskRule.TAX_LATE_SIGNING, "2026-06-30", "70/2025/NĐ-CP", "điểm c khoản 7 Điều 1")]
    [InlineData(RiskRule.TAX_LATE_SIGNING, "2026-07-01", "254/2026/NĐ-CP", "Điểm 7 Phụ lục")]
    [InlineData(RiskRule.TAX_POST_2025_CANCELLED, "2026-06-30", "70/2025/NĐ-CP", "khoản 13 Điều 1")]
    [InlineData(RiskRule.TAX_POST_2025_CANCELLED, "2026-07-01", "91/2026/TT-BTC", "Khoản 1 Điều 10")]
    [InlineData(RiskRule.TAX_CASHLESS_SINGLE, "2026-07-01", "181/2025/NĐ-CP", "Điều 26")]
    [InlineData(RiskRule.TAX_SPLIT_INVOICE_DAY, "2025-07-01", "181/2025/NĐ-CP", "Khoản 3 Điều 26")]
    public void Legal_Basis_Should_Follow_The_Issue_Date(RiskRule rule, string issued, string document, string provision)
    {
        var bases = LegalBasisCatalog.Resolve(rule, DateOnly.Parse(issued));

        bases.Should().Contain(b => (b.Document + " " + b.Provision).Contains(document) && b.Provision.Contains(provision));
        bases.Should().OnlyContain(b => b.EffectiveFrom <= DateOnly.Parse(issued) &&
                                        (b.EffectiveTo == null || b.EffectiveTo >= DateOnly.Parse(issued)) &&
                                        new Uri(b.SourceUrl).Host.EndsWith(".chinhphu.vn"));
    }

    [Theory]
    [InlineData(RiskRule.TAX_LATE_SIGNING, "2025-05-31")]
    [InlineData(RiskRule.TAX_CASHLESS_SINGLE, "2025-06-30")]
    public void Legal_Basis_Should_Be_Empty_Before_The_Rule_Takes_Effect(RiskRule rule, string issued)
    {
        LegalBasisCatalog.Resolve(rule, DateOnly.Parse(issued)).Should().BeEmpty();
    }

    [Fact]
    public void Findings_Should_Not_Expose_Tax_Codes_In_Message_Or_Metrics()
    {
        const string personalTaxCode = "079123456789";
        var findings = TaxRiskRules.FindCashlessRisks(new[] { Invoice(amount: 9_000_000, method: "TM", seller: personalTaxCode) }, Settings)
            .Concat(TaxRiskRules.FindSameDaySplits(
                new[] { Invoice(amount: 3_000_000, seller: personalTaxCode), Invoice(amount: 3_000_000, seller: personalTaxCode) },
                Settings))
            .ToList();

        findings.Should().HaveCount(2);
        findings.Should().OnlyContain(f => !f.Message.Contains(personalTaxCode) &&
                                           !f.Metrics.Values.Contains(personalTaxCode) &&
                                           !f.Key.Contains(personalTaxCode));
    }

    private static RiskInvoice Invoice(
        decimal amount = 1_000_000,
        string? method = "CK",
        string seller = "0100000001",
        string issued = "2026-03-04",
        DateTimeOffset? signed = null,
        InvoiceDirection direction = InvoiceDirection.INPUT) =>
        new(
            Id: Guid.NewGuid(),
            Direction: direction,
            TemplateCode: "1",
            SerialCode: "C26TAA",
            InvoiceNumber: (++_number).ToString("D8"),
            IssueDate: DateOnly.Parse(issued),
            SigningTime: signed,
            PaymentMethod: method,
            SellerTaxCode: seller,
            SellerName: "Người bán giả lập",
            TotalAmountVnd: amount,
            LifecycleStatus: LifecycleStatus.ORIGINAL,
            AuditStatus: AuditStatus.VERIFIED);
}
