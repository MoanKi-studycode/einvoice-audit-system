namespace EInvoiceAudit.Application.Common.Interfaces;

public interface IEmailSyncQueue
{
    void Enqueue(Guid logId);

    ValueTask<Guid> DequeueAsync(CancellationToken cancellationToken);

    bool TryDequeue(out Guid logId);
}
