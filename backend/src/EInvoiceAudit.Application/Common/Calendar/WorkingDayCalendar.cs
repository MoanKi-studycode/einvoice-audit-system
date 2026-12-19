using EInvoiceAudit.Application.Common.Models;

namespace EInvoiceAudit.Application.Common.Calendar;

public static class WorkingDayCalendar
{
    public static bool IsWorkingDay(DateOnly date, WorkingWeek workingWeek, IReadOnlyCollection<DateOnly> holidays) =>
        date.DayOfWeek != DayOfWeek.Sunday &&
        (date.DayOfWeek != DayOfWeek.Saturday || workingWeek == WorkingWeek.MON_SAT) &&
        !holidays.Contains(date);

    public static DateOnly NextWorkingDay(DateOnly date, WorkingWeek workingWeek, IReadOnlyCollection<DateOnly> holidays)
    {
        while (date < DateOnly.MaxValue)
        {
            date = date.AddDays(1);
            if (IsWorkingDay(date, workingWeek, holidays))
            {
                return date;
            }
        }

        return date;
    }
}
