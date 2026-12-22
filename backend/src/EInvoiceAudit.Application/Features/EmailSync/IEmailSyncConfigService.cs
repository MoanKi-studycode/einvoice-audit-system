using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Features.EmailSync;

public interface IEmailSyncConfigService
{
    Task<EmailSyncConfigDto> GetAsync(CancellationToken cancellationToken = default);

    Task<EmailSyncConfigDto> UpdateAsync(UpdateEmailSyncConfigRequest request, CancellationToken cancellationToken = default);

    Task DeleteAsync(CancellationToken cancellationToken = default);

    Task<EmailSyncConnectionTestResultDto> TestConnectionAsync(TestEmailSyncConnectionRequest request, CancellationToken cancellationToken = default);
}
