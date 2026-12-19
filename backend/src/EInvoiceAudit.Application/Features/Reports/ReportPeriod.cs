using EInvoiceAudit.Domain.Exceptions;

namespace EInvoiceAudit.Application.Features.Reports;

internal static class ReportPeriod
{
    public static (DateOnly FromDate, DateOnly ToDate) Resolve(DateOnly? fromDate, DateOnly? toDate)
    {
        var resolvedTo = toDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var resolvedFrom = fromDate ?? new DateOnly(resolvedTo.Year, resolvedTo.Month, 1).AddMonths(-11);

        if (resolvedFrom > resolvedTo)
        {
            throw new DomainException("INVALID_DATE_RANGE", "fromDate must be earlier than or equal to toDate.", 400);
        }

        return (resolvedFrom, resolvedTo);
    }
}
