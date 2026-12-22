using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Common.Interfaces;

public sealed record EmailAttachments(IReadOnlyList<UploadFileInput> Files, int IgnoredCount, string? RejectionCode);

public interface IEmailAttachmentExtractor
{
    EmailAttachments Extract(byte[] rawMessage);
}
