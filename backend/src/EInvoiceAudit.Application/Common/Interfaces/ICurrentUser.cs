using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Common.Interfaces;

public interface ICurrentUser
{
    Guid? UserId { get; }
    Guid? CompanyId { get; }
    string? Email { get; }
    UserRole? Role { get; }
    bool IsAuthenticated { get; }
    string? IpAddress { get; }
}
