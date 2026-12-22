using EInvoiceAudit.Application.Features.Reports;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class VatRateAllocatorTests
{
    private static ExportInvoiceLine Line(int? nature, decimal total, string? rate, decimal vat, int lineNo = 1) =>
        new(lineNo, nature, null, "Hàng", "Cái", 1m, total, 0m, total, rate, vat);

    private static VatRateAllocationInput Vnd(decimal beforeTax, decimal vat, params ExportInvoiceLine[] lines) =>
        new("VND", 1m, beforeTax, vat, beforeTax, vat, InvoiceLineSource.DATABASE, lines);

    [Fact]
    public void Multi_Rate_Invoice_With_Discount_And_Note_Lines_Should_Split_Exactly()
    {
        var result = VatRateAllocator.Allocate(Vnd(1_400_000m, 130_000m,
            Line(1, 1_000_000m, "10%", 100_000m),
            Line(1, 500_000m, "8%", 40_000m),
            Line(3, 100_000m, "10%", 10_000m),
            Line(4, 0m, null, 0m),
            Line(2, 0m, "KCT", 0m)), 1m);

        result.Issue.Should().Be(VatRateAllocationIssue.NONE);
        result.Shares.Should().BeEquivalentTo(new[]
        {
            new VatRateShare(VatRateGroup.RATE_10, "10%", 900_000m, 90_000m),
            new VatRateShare(VatRateGroup.RATE_8, "8%", 500_000m, 40_000m),
            new VatRateShare(VatRateGroup.KCT, "KCT", 0m, 0m)
        });
        result.Shares.Sum(s => s.TaxableVnd).Should().Be(1_400_000m);
        result.Shares.Sum(s => s.VatVnd).Should().Be(130_000m);
    }

    [Theory]
    [InlineData("KCT", VatRateGroup.KCT, "KCT")]
    [InlineData("kkknt", VatRateGroup.KKKNT, "KKKNT")]
    [InlineData("0%", VatRateGroup.RATE_0, "0%")]
    [InlineData("5 %", VatRateGroup.RATE_5, "5%")]
    [InlineData("8,0%", VatRateGroup.RATE_8, "8%")]
    [InlineData("10%", VatRateGroup.RATE_10, "10%")]
    [InlineData("KHAC:3.5%", VatRateGroup.OTHER, "3.5%")]
    [InlineData(null, VatRateGroup.UNCLASSIFIED, VatRateAllocator.UnclassifiedLabel)]
    public void Classify_Should_Map_Rate_Text_To_A_Group(string? rate, VatRateGroup group, string label)
    {
        VatRateAllocator.Classify(rate).Should().Be((group, label));
    }

    [Fact]
    public void Foreign_Currency_Rounding_Difference_Should_Go_To_The_Largest_Group()
    {
        var input = new VatRateAllocationInput("USD", 25_401m, 151.0m, 12.58m, 3_835_551m, 319_545m, InvoiceLineSource.DATABASE, new[]
        {
            Line(1, 100.5m, "10%", 10.05m),
            Line(1, 50.5m, "5%", 2.53m)
        });

        var result = VatRateAllocator.Allocate(input, 1m);

        result.Issue.Should().Be(VatRateAllocationIssue.NONE);
        result.Shares.Should().BeEquivalentTo(new[]
        {
            new VatRateShare(VatRateGroup.RATE_10, "10%", 2_552_800m, 255_280m),
            new VatRateShare(VatRateGroup.RATE_5, "5%", 1_282_751m, 64_265m)
        });
        result.Shares.Sum(s => s.TaxableVnd).Should().Be(3_835_551m);
        result.Shares.Sum(s => s.VatVnd).Should().Be(319_545m);
    }

    [Fact]
    public void Negative_Adjustment_Invoice_Should_Keep_The_Sign()
    {
        var result = VatRateAllocator.Allocate(Vnd(-300_000m, -26_000m,
            Line(1, -200_000m, "10%", -20_000m),
            Line(1, -100_000m, "KHAC:6%", -6_000m)), 1m);

        result.Issue.Should().Be(VatRateAllocationIssue.NONE);
        result.Shares.Should().BeEquivalentTo(new[]
        {
            new VatRateShare(VatRateGroup.RATE_10, "10%", -200_000m, -20_000m),
            new VatRateShare(VatRateGroup.OTHER, "6%", -100_000m, -6_000m)
        });
    }

    [Fact]
    public void Single_Rate_Invoice_Should_Take_The_Invoice_Totals_Even_With_An_Invoice_Level_Discount()
    {
        var result = VatRateAllocator.Allocate(Vnd(900_000m, 90_000m, Line(1, 1_000_000m, "10%", 100_000m)), 1m);

        result.Should().BeEquivalentTo(new VatRateAllocation(
            new[] { new VatRateShare(VatRateGroup.RATE_10, "10%", 900_000m, 90_000m) },
            VatRateAllocationIssue.NONE));
    }

    [Fact]
    public void Multi_Rate_Lines_That_Do_Not_Match_The_Totals_Should_Leave_The_Difference_Unclassified()
    {
        var result = VatRateAllocator.Allocate(Vnd(1_300_000m, 130_000m,
            Line(1, 1_000_000m, "10%", 100_000m),
            Line(1, 500_000m, "8%", 40_000m)), 1m);

        result.Issue.Should().Be(VatRateAllocationIssue.TOTALS_MISMATCH);
        result.Shares.Should().ContainEquivalentOf(new VatRateShare(VatRateGroup.UNCLASSIFIED, VatRateAllocator.UnclassifiedLabel, -200_000m, -10_000m));
        result.Shares.Sum(s => s.TaxableVnd).Should().Be(1_300_000m);
        result.Shares.Sum(s => s.VatVnd).Should().Be(130_000m);
    }

    [Fact]
    public void A_Taxed_Line_Without_A_Rate_Should_Put_The_Whole_Invoice_In_Unclassified()
    {
        var result = VatRateAllocator.Allocate(Vnd(300_000m, 20_000m,
            Line(1, 200_000m, "10%", 20_000m),
            Line(1, 100_000m, null, 0m)), 1m);

        result.Should().BeEquivalentTo(new VatRateAllocation(
            new[] { new VatRateShare(VatRateGroup.UNCLASSIFIED, VatRateAllocator.UnclassifiedLabel, 300_000m, 20_000m) },
            VatRateAllocationIssue.UNRATED_LINE));
    }

    [Theory]
    [InlineData(InvoiceLineSource.NONE, VatRateAllocationIssue.NO_LINES)]
    [InlineData(InvoiceLineSource.UNREADABLE, VatRateAllocationIssue.XML_UNREADABLE)]
    public void Missing_Or_Unreadable_Lines_Should_Not_Guess_A_Rate(InvoiceLineSource source, VatRateAllocationIssue issue)
    {
        var input = Vnd(100_000m, 10_000m, Line(null, 100_000m, "10%", 10_000m)) with { Source = source };

        var result = VatRateAllocator.Allocate(input, 1m);

        result.Issue.Should().Be(issue);
        result.Shares.Should().ContainSingle().Which.Group.Should().Be(VatRateGroup.UNCLASSIFIED);
    }

    [Fact]
    public void Invoice_Without_A_Vnd_Amount_Should_Return_No_Share()
    {
        var input = new VatRateAllocationInput("EUR", null, 100m, 10m, null, null, InvoiceLineSource.DATABASE, new[] { Line(1, 100m, "10%", 10m) });

        VatRateAllocator.Allocate(input, 1m).Should().BeEquivalentTo(new VatRateAllocation(Array.Empty<VatRateShare>(), VatRateAllocationIssue.NOT_CONVERTED));
    }

    [Theory]
    [InlineData(null, ReportExportFormat.STANDARD)]
    [InlineData("", ReportExportFormat.STANDARD)]
    [InlineData("STANDARD", ReportExportFormat.STANDARD)]
    [InlineData("VAT_RATE_SUMMARY", ReportExportFormat.VAT_RATE_SUMMARY)]
    [InlineData("LINE_ITEMS", ReportExportFormat.LINE_ITEMS)]
    public void Known_Formats_Should_Parse(string? value, ReportExportFormat expected)
    {
        ReportExportFormats.TryParse(value, out var format).Should().BeTrue();
        format.Should().Be(expected);
    }

    [Theory]
    [InlineData("MISA_IMPORT")]
    [InlineData("1")]
    [InlineData("line_items")]
    [InlineData(" STANDARD")]
    public void Unknown_Formats_Should_Be_Rejected(string value)
    {
        ReportExportFormats.TryParse(value, out _).Should().BeFalse();
    }
}
