using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Entities;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class CompanyRiskSettingsTests
{
    private const string LegacyJson =
        """{"roundingTolerance": 2, "priceSpikeThresholdPct": 15, "certExpiryAlertDays": [20], "maskSensitiveFieldsForOwner": false}""";

    [Fact]
    public void New_Company_Should_Default_To_Thirty_Percent_Price_Spike()
    {
        CompanySettings.Parse(Company.DefaultSettingsJson).PriceSpikeThresholdPct.Should().Be(30m);
        CompanySettings.Parse(null).PriceSpikeThresholdPct.Should().Be(30m);
    }

    [Fact]
    public void Legacy_Json_Should_Keep_Saved_Values_And_Use_Risk_Defaults()
    {
        var settings = CompanySettings.Parse(LegacyJson);

        settings.RoundingTolerance.Should().Be(2m);
        settings.PriceSpikeThresholdPct.Should().Be(15m);
        settings.EffectiveCertExpiryAlertDays.Should().Equal(20);
        settings.MaskSensitiveFieldsForOwner.Should().BeFalse();
        settings.Risk.CashlessThresholdVnd.Should().Be(5_000_000m);
        settings.Risk.WorkingWeek.Should().Be(WorkingWeek.MON_FRI);
        settings.Risk.PublicHolidays.Should().BeEmpty();
        settings.Risk.ReplacedAdjustedRatioThresholdPct.Should().Be(25m);
        settings.Risk.OfficeHoursStart.Should().Be(new TimeOnly(8, 0));
        settings.Risk.OfficeHoursEnd.Should().Be(new TimeOnly(17, 30));
        settings.Risk.OffHoursRatioThresholdPct.Should().Be(50m);
    }

    [Fact]
    public void Risk_Settings_Should_Round_Trip_Through_Json()
    {
        var original = CompanySettings.Parse(LegacyJson) with
        {
            Risk = new RiskSettings
            {
                CashlessThresholdVnd = 7_500_000m,
                WorkingWeek = WorkingWeek.MON_SAT,
                PublicHolidays = new[] { new DateOnly(2026, 4, 30), new DateOnly(2026, 5, 1) },
                ReplacedAdjustedRatioThresholdPct = 12.5m,
                OfficeHoursStart = new TimeOnly(7, 30),
                OfficeHoursEnd = new TimeOnly(18, 15),
                OffHoursRatioThresholdPct = 60m
            }
        };

        CompanySettings.Parse(original.ToJson()).Should().BeEquivalentTo(original);
    }

    [Fact]
    public void Unusable_Risk_Values_Should_Fall_Back_Without_Losing_Other_Settings()
    {
        var settings = CompanySettings.Parse(
            """
            {"priceSpikeThresholdPct": 22, "maskSensitiveFieldsForOwner": false, "cashlessThresholdVnd": 0, "workingWeek": "SOMETIMES",
             "publicHolidays": ["2026-05-01", "x", "2026-04-30", "2026-05-01"], "replacedAdjustedRatioThresholdPct": 101,
             "officeHoursStart": "18:00", "officeHoursEnd": "09:00", "offHoursRatioThresholdPct": -1}
            """);

        settings.PriceSpikeThresholdPct.Should().Be(22m);
        settings.MaskSensitiveFieldsForOwner.Should().BeFalse();
        settings.Risk.Should().BeEquivalentTo(new RiskSettings
        {
            PublicHolidays = new[] { new DateOnly(2026, 4, 30), new DateOnly(2026, 5, 1) }
        });
    }
}
