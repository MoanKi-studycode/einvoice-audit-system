using EInvoiceAudit.Application.Common.Models;

namespace EInvoiceAudit.Application.Common.Interfaces;

public interface ICrlSnapshotProvider
{
    IReadOnlyList<CrlSnapshot> FindForSellerSignature(byte[] xmlContent);
}

public interface IEvidenceReportRenderer
{
    byte[] Render(EvidenceReport report);
}

public interface IEvidenceTimestampProvider
{
    Task<byte[]?> RequestTokenAsync(byte[] manifestSha256, CancellationToken cancellationToken = default);
}
