using EInvoiceAudit.Application.Common.Interfaces;

namespace EInvoiceAudit.Infrastructure.Security;

public sealed class NoEvidenceTimestampProvider : IEvidenceTimestampProvider
{
    public Task<byte[]?> RequestTokenAsync(byte[] manifestSha256, CancellationToken cancellationToken = default) =>
        Task.FromResult<byte[]?>(null);
}
