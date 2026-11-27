using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Features.Upload;

public interface IInvoiceUploadService
{
    Task<BatchUploadResponse> UploadBatchAsync(
        IReadOnlyList<UploadFileInput> files,
        InvoiceDirection direction,
        CancellationToken cancellationToken = default);
}
