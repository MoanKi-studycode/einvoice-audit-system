using EInvoiceAudit.Application.Common.Calendar;
using EInvoiceAudit.Application.Common.Models;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class WorkingDayCalendarTests
{
    [Theory]
    [InlineData("2026-03-04", WorkingWeek.MON_FRI, "2026-03-05")]
    [InlineData("2026-03-06", WorkingWeek.MON_FRI, "2026-03-09")]
    [InlineData("2026-03-06", WorkingWeek.MON_SAT, "2026-03-07")]
    [InlineData("2026-03-07", WorkingWeek.MON_FRI, "2026-03-09")]
    [InlineData("2026-03-07", WorkingWeek.MON_SAT, "2026-03-09")]
    [InlineData("2026-03-08", WorkingWeek.MON_SAT, "2026-03-09")]
    public void NextWorkingDay_Should_Follow_The_Working_Week(string from, WorkingWeek week, string expected)
    {
        WorkingDayCalendar.NextWorkingDay(DateOnly.Parse(from), week, Array.Empty<DateOnly>())
            .Should().Be(DateOnly.Parse(expected));
    }

    [Fact]
    public void NextWorkingDay_Should_Skip_Consecutive_Holidays_Joined_To_A_Weekend()
    {
        var holidays = Enumerable.Range(0, 5).Select(offset => new DateOnly(2026, 2, 16).AddDays(offset)).ToArray();

        WorkingDayCalendar.NextWorkingDay(new DateOnly(2026, 2, 13), WorkingWeek.MON_FRI, holidays)
            .Should().Be(new DateOnly(2026, 2, 23));
        WorkingDayCalendar.NextWorkingDay(new DateOnly(2026, 2, 13), WorkingWeek.MON_SAT, holidays)
            .Should().Be(new DateOnly(2026, 2, 14));
    }

    [Fact]
    public void NextWorkingDay_Should_Not_Throw_At_The_End_Of_The_Calendar()
    {
        WorkingDayCalendar.NextWorkingDay(DateOnly.MaxValue, WorkingWeek.MON_FRI, Array.Empty<DateOnly>())
            .Should().Be(DateOnly.MaxValue);
    }
}
