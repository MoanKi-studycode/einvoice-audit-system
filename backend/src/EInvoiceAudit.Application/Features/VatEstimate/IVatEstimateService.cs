using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Features.VatEstimate;

public interface IVatEstimateService
{
    Task<VatEstimateResponse> GetEstimateAsync(VatEstimateQuery query, CancellationToken cancellationToken = default);
}
