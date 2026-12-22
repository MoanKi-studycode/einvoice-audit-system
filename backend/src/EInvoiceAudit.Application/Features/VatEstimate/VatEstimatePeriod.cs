namespace EInvoiceAudit.Application.Features.VatEstimate;

public static class VatEstimatePeriod
{
    public static (DateOnly FromDate, DateOnly ToDate) Resolve(int year, VatPeriodType type, int? period)
    {
        var (from, months) = type switch
        {
            VatPeriodType.MONTH => (new DateOnly(year, period!.Value, 1), 1),
            VatPeriodType.QUARTER => (new DateOnly(year, (period!.Value - 1) * 3 + 1, 1), 3),
            _ => (new DateOnly(year, 1, 1), 12)
        };

        return (from, from.AddMonths(months).AddDays(-1));
    }
}
