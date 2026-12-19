namespace EInvoiceAudit.Application.Features.TaxRisk;

public interface ITaxRiskScanner
{
    Task<TaxRiskScanResult> ScanAsync(TaxRiskScanRequest request, CancellationToken cancellationToken = default);
}
