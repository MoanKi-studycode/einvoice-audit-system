using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;

namespace EInvoiceAudit.Application.Features.TaxRisk;

public sealed record CashlessVoucherScope(
    IReadOnlyList<RiskInvoice> SingleInvoices,
    IReadOnlyList<IReadOnlyList<RiskInvoice>> SameDayGroups)
{
    public static CashlessVoucherScope Resolve(IEnumerable<RiskInvoice> invoices, RiskSettings settings)
    {
        var inScope = invoices.Where(TaxRiskRules.IsCashlessScope).ToList();
        var threshold = settings.CashlessThresholdVnd;

        var singles = inScope.Where(invoice => invoice.TotalAmountVnd >= threshold).ToList();
        var groups = inScope
            .Where(invoice => invoice.TotalAmountVnd < threshold)
            .GroupBy(invoice => (Seller: TaxCodeNormalizer.Normalize(invoice.SellerTaxCode), invoice.IssueDate))
            .Where(group => group.Key.Seller is not null && group.Sum(invoice => invoice.TotalAmountVnd) >= threshold)
            .Select(group => (IReadOnlyList<RiskInvoice>)group
                .Where(invoice => invoice.TotalAmountVnd != 0m)
                .OrderBy(invoice => invoice.InvoiceNumber, StringComparer.Ordinal)
                .ToList())
            .Where(group => group.Count(invoice => invoice.TotalAmountVnd > 0m) >= 2)
            .ToList();

        return new CashlessVoucherScope(singles, groups);
    }
}
