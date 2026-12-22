using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Common.Security;

public sealed class CurrentUserOverride
{
    public ICurrentUser? User { get; private set; }

    public void Use(ICurrentUser user)
    {
        if (User is not null)
        {
            throw new InvalidOperationException("The scope already acts for another user.");
        }

        User = user;
    }
}

public sealed record SystemCurrentUser(Guid UserId, Guid CompanyId, string Email) : ICurrentUser
{
    Guid? ICurrentUser.UserId => UserId;
    Guid? ICurrentUser.CompanyId => CompanyId;
    string? ICurrentUser.Email => Email;
    public UserRole? Role => UserRole.ACCOUNTANT;
    public bool IsAuthenticated => true;
    public string? IpAddress => null;
}
