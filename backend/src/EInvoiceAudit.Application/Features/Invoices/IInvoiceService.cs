using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Features.Invoices;

public interface IInvoiceService
{
    Task<InvoiceListResponse> ListAsync(InvoiceListQuery query, CancellationToken cancellationToken = default);

    Task<InvoiceDetailDto> GetByIdAsync(Guid invoiceId, CancellationToken cancellationToken = default);

    Task<InvoiceAuditHistoryDto> GetAuditHistoryAsync(Guid invoiceId, CancellationToken cancellationToken = default);

    Task<InvoiceDetailDto> AttachXmlAsync(Guid invoiceId, UploadFileInput file, CancellationToken cancellationToken = default);

    Task<InvoiceDetailDto> UpdateManualKeyAsync(Guid invoiceId, ManualKeyRequest request, CancellationToken cancellationToken = default);

    Task<InvoiceDetailDto> RetryChecksAsync(Guid invoiceId, CancellationToken cancellationToken = default);

    Task<SoftDeleteInvoiceResponse> SoftDeleteAsync(Guid invoiceId, SoftDeleteInvoiceRequest request, CancellationToken cancellationToken = default);

    Task<RestoreInvoiceResponse> RestoreAsync(Guid invoiceId, CancellationToken cancellationToken = default);

    Task<BinaryFileResponse> DownloadFileAsync(Guid invoiceId, Guid fileId, CancellationToken cancellationToken = default);

    Task<BinaryFileResponse> ExportZipAsync(ExportZipRequest request, CancellationToken cancellationToken = default);
}
