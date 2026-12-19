using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Features.TaxRisk;

public static class TaxRiskKpis
{
    public static TaxRiskKpiDto Calculate(IReadOnlyCollection<RiskFinding> findings) =>
        new(
            TotalFindings: findings.Count,
            ReviewAmountVnd: findings
                .Where(finding => finding.Rule != RiskRule.ANOMALY_NUMBER_GAP)
                .SelectMany(finding => finding.Invoices)
                .DistinctBy(invoice => invoice.Id)
                .Sum(invoice => invoice.TotalAmountVnd ?? 0m),
            SigningAndCashlessCount: findings.Count(finding => finding.Rule is RiskRule.TAX_LATE_SIGNING or RiskRule.TAX_CASHLESS_SINGLE),
            SplitGroupCount: findings.Count(finding => finding.Rule == RiskRule.TAX_SPLIT_INVOICE_DAY));
}
