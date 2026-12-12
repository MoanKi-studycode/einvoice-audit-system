using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public static class AuthTestUsers
{
    public const string Password = "Secret@123";
    public const string SeedAdminEmail = "admin@local.test";

    public static async Task<User> CreateAsync<TEntryPoint>(
        WebApplicationFactory<TEntryPoint> factory,
        UserRole role,
        string prefix)
        where TEntryPoint : class
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var companyId = await db.Users
            .Where(u => u.Email == SeedAdminEmail)
            .Select(u => u.CompanyId)
            .SingleAsync();

        var user = new User
        {
            CompanyId = companyId,
            Email = $"{prefix}-{Guid.NewGuid():N}@local.test",
            PasswordHash = hasher.Hash(Password),
            FullName = $"Session test {prefix}",
            Role = role,
            IsActive = true
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    public static async Task PurgeAsync<TEntryPoint>(WebApplicationFactory<TEntryPoint> factory, params Guid[] userIds)
        where TEntryPoint : class
    {
        if (userIds.Length == 0)
        {
            return;
        }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entityIds = userIds.Select(id => id.ToString()).ToArray();

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM audit_logs WHERE user_id = ANY({userIds}) OR (entity_type = 'User' AND entity_id = ANY({entityIds}))");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM revoked_refresh_tokens WHERE user_id = ANY({userIds})");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM users WHERE id = ANY({userIds})");
    }
}
