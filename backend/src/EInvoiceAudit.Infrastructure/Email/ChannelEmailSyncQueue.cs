using System.Threading.Channels;
using EInvoiceAudit.Application.Common.Interfaces;

namespace EInvoiceAudit.Infrastructure.Email;

public sealed class ChannelEmailSyncQueue : IEmailSyncQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });

    public void Enqueue(Guid logId) => _channel.Writer.TryWrite(logId);

    public ValueTask<Guid> DequeueAsync(CancellationToken cancellationToken) => _channel.Reader.ReadAsync(cancellationToken);

    public bool TryDequeue(out Guid logId) => _channel.Reader.TryRead(out logId);
}
