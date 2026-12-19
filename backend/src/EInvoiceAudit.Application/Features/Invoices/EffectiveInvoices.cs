using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Features.Invoices;

public static class EffectiveInvoices
{
    public static IQueryable<Invoice> WhereLifecycleActive(this IQueryable<Invoice> invoices) =>
        invoices.Where(i => !i.Deleted &&
                            i.LifecycleStatus != LifecycleStatus.REPLACED &&
                            i.LifecycleStatus != LifecycleStatus.CANCELLED);

    public static IQueryable<Invoice> WhereNotInvalid(this IQueryable<Invoice> invoices) =>
        invoices.Where(i => !i.Deleted && i.AuditStatus != AuditStatus.INVALID);

    public static IQueryable<Invoice> WhereCountedInTotals(this IQueryable<Invoice> invoices) =>
        invoices.WhereLifecycleActive().Where(i => i.AuditStatus != AuditStatus.INVALID);
}
