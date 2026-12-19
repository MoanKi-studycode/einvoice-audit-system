using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Features.Evidence;

public interface IEvidencePackService
{
    Task<BinaryFileResponse> ExportAsync(Guid invoiceId, CancellationToken cancellationToken = default);
}
