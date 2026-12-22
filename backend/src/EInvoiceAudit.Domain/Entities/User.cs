using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Domain.Entities;

public class User : AuditableEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsSystemAccount { get; set; }
    public int SessionVersion { get; set; }
    public DateTimeOffset? SessionsRevokedAt { get; set; }

    public Company Company { get; set; } = null!;
}
