using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Features.Reconciliation;

public interface IReconciliationService
{
    Task<ReconciliationRunResponse> RunAsync(ReconciliationRunRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ReconciliationSessionListItemDto>> ListSessionsAsync(CancellationToken cancellationToken = default);

    Task<ReconciliationRunResponse> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken = default);
}
