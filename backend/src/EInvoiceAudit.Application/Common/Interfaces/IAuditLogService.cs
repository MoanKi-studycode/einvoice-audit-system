namespace EInvoiceAudit.Application.Common.Interfaces;

public interface IAuditLogService
{
    Task WriteAsync(
        Guid companyId,
        Guid? userId,
        string action,
        string entityType,
        string? entityId = null,
        object? payload = null,
        string? ipAddress = null,
        CancellationToken cancellationToken = default);
}
