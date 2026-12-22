namespace EInvoiceAudit.Application.Common.Interfaces;

public interface IEmailSyncLock
{
    Task<IAsyncDisposable?> TryAcquireAsync(Guid configId, CancellationToken cancellationToken = default);
}
