using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.PriceHistory;

public static class PriceHistoryReader
{
    public static async Task<IReadOnlyList<PricePoint>> LoadAsync(
        IAppDbContext dbContext,
        Guid companyId,
        InvoiceDirection? direction,
        DateOnly fromDate,
        DateOnly toDate,
        CancellationToken cancellationToken)
    {
        var invoices = dbContext.Invoices
            .AsNoTracking()
            .WhereCountedInTotals()
            .Where(invoice => invoice.CompanyId == companyId && invoice.IssueDate <= toDate);
        if (direction is { } selected)
        {
            invoices = invoices.Where(invoice => invoice.Direction == selected);
        }

        var sellersInPeriod = invoices.Where(invoice => invoice.IssueDate >= fromDate).Select(invoice => invoice.SellerTaxCode);
        var rows = await (
                from invoice in invoices
                join item in dbContext.InvoiceItems.AsNoTracking() on invoice.Id equals item.InvoiceId
                where item.UnitPrice > 0m && sellersInPeriod.Contains(invoice.SellerTaxCode)
                select new
                {
                    item.InvoiceId,
                    item.LineNo,
                    invoice.SellerTaxCode,
                    item.ItemName,
                    item.Unit,
                    invoice.IssueDate,
                    item.UnitPrice,
                    invoice.CurrencyCode,
                    invoice.ExchangeRate,
                    invoice.RelatedInvoiceRef
                })
            .ToListAsync(cancellationToken);

        var points = new List<PricePoint>(rows.Count);
        foreach (var row in rows)
        {
            if (VndCurrencyConverter.ResolveEffectiveRate(row.CurrencyCode, row.ExchangeRate) is not { } rate ||
                InvoiceLifecycleSynchronizer.IsAdjustment(row.RelatedInvoiceRef))
            {
                continue;
            }

            points.Add(new PricePoint(
                row.InvoiceId,
                row.LineNo,
                row.SellerTaxCode,
                row.ItemName,
                row.Unit,
                row.IssueDate,
                Math.Round(row.UnitPrice * rate, 2, MidpointRounding.AwayFromZero)));
        }

        return points;
    }
}
