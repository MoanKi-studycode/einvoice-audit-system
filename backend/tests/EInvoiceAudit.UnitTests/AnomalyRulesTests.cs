using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Features.PriceHistory;
using EInvoiceAudit.Application.Features.TaxRisk;
using EInvoiceAudit.Domain.Enums;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class AnomalyRulesTests
{
    private static readonly RiskSettings Settings = new();
    private static readonly DateOnly PeriodStart = new(2026, 3, 1);
    private static readonly DateOnly PeriodDay = new(2026, 3, 4);

    [Theory]
    [InlineData(new[] { 100, 100 }, 200, null)]
    [InlineData(new[] { 100, 100, 100 }, 130, null)]
    [InlineData(new[] { 100, 100, 100 }, 131, 31.0)]
    [InlineData(new[] { 100, 100, 100 }, 70, null)]
    [InlineData(new[] { 100, 100, 100 }, 69, -31.0)]
    [InlineData(new[] { 100, 100, 100, 90000 }, 150, 50.0)]
    [InlineData(new[] { 100, 120, 80, 200 }, 220, 100.0)]
    public void Price_Spike_Should_Use_The_Median_Of_At_Least_Three_Invoices(int[] history, int current, double? expected)
    {
        var points = history.Select((price, index) => Point(price, new DateOnly(2026, 1, index + 1))).Append(Point(current, PeriodDay));

        var spikes = PriceSpikeDetector.Detect(points, PeriodStart, 30m).Spikes;

        spikes.Select(spike => spike.ChangePercent).Should().Equal(expected is null ? Array.Empty<decimal>() : new[] { (decimal)expected });
    }

    [Theory]
    [InlineData(new[] { 100, 100, 200 }, true)]
    [InlineData(new[] { 100, 100, 100, 200, 200 }, false)]
    [InlineData(new[] { 20, 50, 100, 250, 900 }, false)]
    public void Price_Spike_Should_Skip_And_Report_Items_Without_A_Stable_Price(int[] history, bool compared)
    {
        var current = Point(1000, PeriodDay);
        var points = history.Select((price, index) => Point(price, new DateOnly(2026, 1, index + 1))).Append(current);

        var result = PriceSpikeDetector.Detect(points, PeriodStart, 30m);

        result.Spikes.Should().HaveCount(compared ? 1 : 0);
        result.UnstableItemInvoiceIds.Should().Equal(compared ? Array.Empty<Guid>() : new[] { current.InvoiceId });
    }

    [Fact]
    public void Price_Spike_Should_Count_Invoices_Not_Lines()
    {
        var invoiceId = Guid.NewGuid();
        var points = Enumerable.Range(1, 3)
            .Select(line => Point(100, new DateOnly(2026, 1, 1)) with { InvoiceId = invoiceId, LineNo = line })
            .Append(Point(500, PeriodDay));

        PriceSpikeDetector.Detect(points, PeriodStart, 30m).Spikes.Should().BeEmpty();
    }

    [Fact]
    public void Price_Spike_Should_Match_Name_Variants_But_Not_Other_Units_Or_Sellers()
    {
        var history = new[] { "Giấy in  A4", "GIẤY IN A4", "giay in a4." }
            .Select((name, index) => Point(100, new DateOnly(2026, 1, index + 1)) with { ItemName = name })
            .ToList();

        PriceSpikeDetector.Detect(history.Append(Point(200, PeriodDay)), PeriodStart, 30m).Spikes.Should().ContainSingle();
        PriceSpikeDetector.Detect(history.Append(Point(200, PeriodDay) with { Unit = "Thùng" }), PeriodStart, 30m).Spikes.Should().BeEmpty();
        PriceSpikeDetector.Detect(history.Append(Point(200, PeriodDay) with { SellerTaxCode = "0100000009" }), PeriodStart, 30m).Spikes.Should().BeEmpty();
    }

    [Fact]
    public void Price_Spike_Should_Use_Only_Strictly_Earlier_Days_And_Report_Only_The_Period()
    {
        var sameDay = new[] { 100, 100, 100, 500 }.Select(price => Point(price, PeriodDay));
        var beforePeriod = new[] { 100, 100, 100, 500 }.Select((price, index) => Point(price, new DateOnly(2026, 1, index + 1)));

        PriceSpikeDetector.Detect(sameDay, PeriodStart, 30m).Spikes.Should().BeEmpty();
        PriceSpikeDetector.Detect(beforePeriod, PeriodStart, 30m).Spikes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(2, 4, false)]
    [InlineData(1, 5, false)]
    [InlineData(2, 5, true)]
    [InlineData(2, 8, false)]
    [InlineData(3, 11, true)]
    public void Correction_Ratio_Should_Need_Five_Invoices_And_Exceed_The_Threshold(int corrected, int total, bool expected)
    {
        var invoices = Enumerable.Range(1, total)
            .Select(number => Invoice(number) with
            {
                LifecycleStatus = number > corrected
                    ? LifecycleStatus.ORIGINAL
                    : number % 2 == 0 ? LifecycleStatus.ADJUSTED : LifecycleStatus.REPLACED
            })
            .ToList();

        var findings = AnomalyRules.FindFrequentCorrections(invoices, Settings);

        findings.Should().HaveCount(expected ? 1 : 0);
        findings.Where(f => f.Severity != RiskSeverity.MEDIUM || f.Invoices.Count != corrected).Should().BeEmpty();
        AnomalyRules.FindFrequentCorrections(invoices.Select(i => i with { Direction = InvoiceDirection.OUTPUT }), Settings).Should().BeEmpty();
    }

    [Theory]
    [InlineData("2026-03-04T01:00:00Z", false)]
    [InlineData("2026-03-04T00:59:59Z", true)]
    [InlineData("2026-03-04T10:30:00Z", false)]
    [InlineData("2026-03-04T10:30:01Z", true)]
    [InlineData("2026-03-07T03:00:00Z", true)]
    [InlineData("2026-03-06T17:30:00Z", true)]
    public void Off_Hours_Should_Use_Vietnam_Time_And_Weekends(string signed, bool expected)
    {
        var invoices = Enumerable.Range(1, 5).Select(number => Invoice(number) with { SigningTime = DateTimeOffset.Parse(signed) }).ToList();

        var findings = AnomalyRules.FindOffHoursSigning(invoices, Settings);

        findings.Should().HaveCount(expected ? 1 : 0);
        findings.Where(f => f.Severity != RiskSeverity.INFO).Should().BeEmpty();
    }

    [Fact]
    public void Off_Hours_Should_Need_More_Than_Half_Of_Five_Signed_Invoices()
    {
        var evening = DateTimeOffset.Parse("2026-03-04T13:00:00Z");
        var morning = DateTimeOffset.Parse("2026-03-04T03:00:00Z");

        AnomalyRules.FindOffHoursSigning(Signed(evening, 4).Append(Invoice(9)), Settings).Should().BeEmpty();
        AnomalyRules.FindOffHoursSigning(Signed(evening, 3).Concat(Signed(morning, 3)), Settings).Should().BeEmpty();
        AnomalyRules.FindOffHoursSigning(Signed(evening, 4).Concat(Signed(morning, 3)), Settings).Should().ContainSingle();
    }

    [Fact]
    public void Number_Gaps_Should_Be_Returned_As_Ranges()
    {
        var finding = AnomalyRules.FindNumberGaps(Numbers("00000001", "2", "00000005", "00000009")).Should().ContainSingle().Subject;

        finding.NumberRanges.Should().Equal(new NumberRange(3, 4), new NumberRange(6, 8));
        finding.Metrics["numberCount"].Should().Be("5");
        finding.Severity.Should().Be(RiskSeverity.INFO);
        finding.Message.Should().Contain("chưa có trong hệ thống").And.NotContain("mất");
        finding.Invoices.Select(i => i.InvoiceNumber).Should().Equal("2", "00000009");
        finding.LegalBases.Should().ContainSingle().Which.Document.Should().Contain("123/2020");
    }

    [Fact]
    public void Number_Gaps_Should_Handle_The_Full_Range_Without_Expanding_It()
    {
        var before = GC.GetAllocatedBytesForCurrentThread();

        var finding = AnomalyRules.FindNumberGaps(Numbers("1", "99999999")).Single();

        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(1_000_000);
        finding.NumberRanges.Should().Equal(new NumberRange(2, 99_999_998));
    }

    [Fact]
    public void Number_Gaps_Should_Ignore_Unparseable_Numbers()
    {
        AnomalyRules.FindNumberGaps(Numbers("1", "2", "ABC", "", "12-5", "٣", "0", "123456789012345678901")).Should().BeEmpty();
    }

    [Fact]
    public void Number_Gaps_Should_Not_Cross_Years_Serials_Or_Templates()
    {
        var start = Invoice(1);
        var entries = new[]
        {
            start,
            Invoice(50) with { IssueDate = new DateOnly(2025, 12, 31) },
            Invoice(60) with { SerialCode = "C26TBB" },
            Invoice(70) with { TemplateCode = "2" }
        };

        AnomalyRules.FindNumberGaps(entries.Select(i => new NumberedInvoice(i, false))).Should().BeEmpty();
    }

    [Fact]
    public void Number_Gaps_Should_Separate_Invalid_And_Deleted_And_Keep_Replaced()
    {
        var entries = new[]
        {
            new NumberedInvoice(Invoice(1), false),
            new NumberedInvoice(Invoice(2) with { LifecycleStatus = LifecycleStatus.REPLACED }, false),
            new NumberedInvoice(Invoice(3) with { AuditStatus = AuditStatus.INVALID }, false),
            new NumberedInvoice(Invoice(4), true),
            new NumberedInvoice(Invoice(5), true),
            new NumberedInvoice(Invoice(6), true),
            new NumberedInvoice(Invoice(6), false),
            new NumberedInvoice(Invoice(9), true)
        };

        var findings = AnomalyRules.FindNumberGaps(entries);

        findings.Select(f => f.Metrics["numberState"]).Should().Equal("INVALID", "SOFT_DELETED");
        findings[0].NumberRanges.Should().Equal(new NumberRange(3, 3));
        findings[1].NumberRanges.Should().Equal(new NumberRange(4, 5));
        findings.Select(f => f.Key).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Number_Gap_Legal_Basis_Should_Cover_Both_Sides_Of_The_Change()
    {
        var entries = new[] { Invoice(1), Invoice(5) with { IssueDate = new DateOnly(2026, 7, 2) } };

        AnomalyRules.FindNumberGaps(entries.Select(i => new NumberedInvoice(i, false))).Single()
            .LegalBases.Select(b => b.Provision).Should().Equal("Khoản 3 Điều 10", "Điểm 2 Phụ lục");
    }

    private static IEnumerable<RiskInvoice> Signed(DateTimeOffset signingTime, int count) =>
        Enumerable.Range(1, count).Select(number => Invoice(number) with { SigningTime = signingTime });

    private static IEnumerable<NumberedInvoice> Numbers(params string[] numbers) =>
        numbers.Select(number => new NumberedInvoice(Invoice(0) with { InvoiceNumber = number }, false));

    private static PricePoint Point(decimal price, DateOnly issued) =>
        new(Guid.NewGuid(), 1, "0100000001", "Giấy in A4", "Ram", issued, price);

    private static RiskInvoice Invoice(int number) =>
        new(
            Id: Guid.NewGuid(),
            Direction: InvoiceDirection.INPUT,
            TemplateCode: "1",
            SerialCode: "C26TAA",
            InvoiceNumber: number.ToString("D8"),
            IssueDate: PeriodDay,
            SigningTime: null,
            PaymentMethod: "CK",
            SellerTaxCode: "0100000001",
            SellerName: "Người bán giả lập",
            TotalAmountVnd: 1_000_000m,
            LifecycleStatus: LifecycleStatus.ORIGINAL,
            AuditStatus: AuditStatus.VERIFIED);
}
