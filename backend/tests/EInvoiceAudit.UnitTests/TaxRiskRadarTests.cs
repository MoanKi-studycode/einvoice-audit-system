using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.TaxRisk;
using EInvoiceAudit.Application.Validators;
using EInvoiceAudit.Domain.Enums;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class TaxRiskRadarTests
{
    private static readonly UpdateRiskThresholdsRequest Valid = new(
        5_000_000m,
        WorkingWeek.MON_FRI,
        Array.Empty<DateOnly>(),
        25m,
        new TimeOnly(8, 0),
        new TimeOnly(17, 30),
        50m);

    public static TheoryData<UpdateRiskThresholdsRequest, string> InvalidThresholds => new()
    {
        { Valid with { CashlessThresholdVnd = 0m }, "CashlessThresholdVnd" },
        { Valid with { CashlessThresholdVnd = 1_000_000_001m }, "CashlessThresholdVnd" },
        { Valid with { WorkingWeek = null }, "WorkingWeek" },
        { Valid with { WorkingWeek = (WorkingWeek)9 }, "WorkingWeek" },
        { Valid with { PublicHolidays = null }, "PublicHolidays" },
        { Valid with { PublicHolidays = new DateOnly[201] }, "PublicHolidays" },
        { Valid with { ReplacedAdjustedRatioThresholdPct = 0m }, "ReplacedAdjustedRatioThresholdPct" },
        { Valid with { OffHoursRatioThresholdPct = 100.01m }, "OffHoursRatioThresholdPct" },
        { Valid with { OfficeHoursStart = null }, "OfficeHoursStart" },
        { Valid with { OfficeHoursStart = new TimeOnly(8, 0, 1) }, "OfficeHoursStart" },
        { Valid with { OfficeHoursEnd = new TimeOnly(8, 0) }, "OfficeHoursEnd" }
    };

    [Fact]
    public void Default_Thresholds_Should_Be_Valid()
    {
        new UpdateRiskThresholdsRequestValidator().Validate(Valid).IsValid.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(InvalidThresholds))]
    public void Invalid_Thresholds_Should_Name_The_Field(UpdateRiskThresholdsRequest request, string field)
    {
        new UpdateRiskThresholdsRequestValidator().Validate(request).Errors.Select(e => e.PropertyName).Distinct().Should().Equal(field);
    }

    [Fact]
    public void Kpis_Should_Count_Each_Invoice_Once_And_Skip_Unconverted_And_Number_Gaps()
    {
        var shared = Invoice(10m);
        var findings = new[]
        {
            Finding(RiskRule.TAX_CASHLESS_SINGLE, shared),
            Finding(RiskRule.TAX_LATE_SIGNING, shared),
            Finding(RiskRule.TAX_SPLIT_INVOICE_DAY, Invoice(3m), Invoice(null)),
            Finding(RiskRule.ANOMALY_NUMBER_GAP, Invoice(1000m))
        };

        TaxRiskKpis.Calculate(findings).Should().Be(new TaxRiskKpiDto(4, 13m, 2, 1));
        TaxRiskKpis.Calculate(Array.Empty<RiskFinding>()).Should().Be(new TaxRiskKpiDto(0, 0m, 0, 0));
    }

    [Fact]
    public void Every_Rule_And_Reason_Should_Have_A_Vietnamese_Label()
    {
        var labels = RepositoryFiles.Read("frontend/src/features/reports/taxRiskLabels.ts");

        Enum.GetNames<RiskRule>().Concat(Enum.GetNames<UnevaluatedReason>()).Concat(Enum.GetNames<RiskSeverity>())
            .Where(name => !labels.Contains($"{name}:", StringComparison.Ordinal))
            .Should().BeEmpty();
    }

    private static RiskFinding Finding(RiskRule rule, params RiskInvoice[] invoices) =>
        new(rule, RiskSeverity.MEDIUM, "x", invoices, new Dictionary<string, string>(), Array.Empty<LegalBasis>());

    private static RiskInvoice Invoice(decimal? amount) =>
        new(Guid.NewGuid(), InvoiceDirection.INPUT, "1", "C26TAA", "1", new DateOnly(2026, 3, 4), null, null, "0100000001", "x", amount, LifecycleStatus.ORIGINAL, AuditStatus.VERIFIED);
}
