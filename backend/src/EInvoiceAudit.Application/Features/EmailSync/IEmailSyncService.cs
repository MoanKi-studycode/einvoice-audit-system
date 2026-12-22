using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Features.EmailSync;

public interface IEmailSyncService
{
    Task<EmailSyncRunStartedDto> StartManualRunAsync(CancellationToken cancellationToken = default);

    Task<EmailSyncStatusDto> GetStatusAsync(CancellationToken cancellationToken = default);

    Task<EmailSyncLogListResponse> ListLogsAsync(EmailSyncLogListQuery query, CancellationToken cancellationToken = default);

    Task<EmailSyncLogDetailDto> GetLogAsync(Guid logId, CancellationToken cancellationToken = default);
}
