using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.EmailSync;

public static class EmailSyncSystemAccount
{
    public const string FullName = "Đồng bộ email";
    public const string LockedPasswordHash = "!system-account-login-disabled";

    public static string EmailFor(Guid companyId) => $"email-sync.{companyId:N}@system.invalid";

    public static async Task<User> EnsureAsync(IAppDbContext db, Guid companyId, CancellationToken cancellationToken)
    {
        var user = await db.Users
            .FirstOrDefaultAsync(u => u.CompanyId == companyId && u.IsSystemAccount, cancellationToken);
        if (user is not null)
        {
            if (user.IsActive || user.PasswordHash != LockedPasswordHash)
            {
                user.IsActive = false;
                user.PasswordHash = LockedPasswordHash;
                user.SessionVersion++;
                await db.SaveChangesAsync(cancellationToken);
            }

            return user;
        }

        user = new User
        {
            CompanyId = companyId,
            Email = EmailFor(companyId),
            FullName = FullName,
            Role = UserRole.ACCOUNTANT,
            IsActive = false,
            IsSystemAccount = true,
            PasswordHash = LockedPasswordHash
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);
        return user;
    }
}
