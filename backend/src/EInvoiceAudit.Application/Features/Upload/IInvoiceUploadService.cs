using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Features.Upload;

public interface IInvoiceUploadService
{
    UploadLimitsDto GetUploadLimits();

    Task EnsureBatchFileCountAsync(int fileCount, CancellationToken cancellationToken = default);

    Task<BatchUploadResponse> UploadBatchAsync(
        IReadOnlyList<UploadFileInput> files,
        InvoiceDirection direction,
        CancellationToken cancellationToken = default);
}
