using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Features.TaxRisk;

public interface ITaxRiskRadarService
{
    Task<TaxRiskRadarResponse> GetRadarAsync(TaxRiskRadarQuery query, CancellationToken cancellationToken = default);
}
