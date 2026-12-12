using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.Infrastructure.Security;

public sealed class UserSessionService : IUserSessionService
{
    private readonly AppDbContext _dbContext;
    private readonly IMemoryCache _cache;
    private readonly TimeProvider _timeProvider;
    private readonly LoginProtectionOptions _options;

    public UserSessionService(
        AppDbContext dbContext,
        IMemoryCache cache,
        TimeProvider timeProvider,
        IOptions<LoginProtectionOptions> options)
    {
        _dbContext = dbContext;
        _cache = cache;
        _timeProvider = timeProvider;
        _options = options.Value;
    }

    public static string CacheKey(Guid userId) => $"user-session:{userId:N}";

    public async Task<bool> IsAccessTokenSessionValidAsync(
        Guid userId,
        Guid companyId,
        int sessionVersion,
        UserRole? role,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await GetSnapshotAsync(userId, cancellationToken);
        return snapshot is not null &&
            snapshot.IsActive &&
            snapshot.CompanyId == companyId &&
            snapshot.SessionVersion == sessionVersion &&
            (role is null || snapshot.Role == role);
    }

    public async Task<bool> TryConsumeRefreshTokenAsync(
        RefreshTokenClaims claims,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claims);

        var now = _timeProvider.GetUtcNow();
        if (string.IsNullOrWhiteSpace(claims.Jti) || claims.ExpiresAtUtc <= now)
        {
            return false;
        }

        var jti = claims.Jti.Trim();
        var userId = claims.UserId;
        var expiresAt = claims.ExpiresAtUtc.ToUniversalTime();

        var inserted = await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO revoked_refresh_tokens (jti, user_id, expires_at, revoked_at) VALUES ({jti}, {userId}, {expiresAt}, {now}) ON CONFLICT (jti) DO NOTHING",
            cancellationToken);

        return inserted == 1;
    }

    public async Task RevokeAllSessionsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        try
        {
            await _dbContext.Users
                .IgnoreQueryFilters()
                .Where(u => u.Id == userId)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(u => u.SessionVersion, u => u.SessionVersion + 1)
                        .SetProperty(u => u.SessionsRevokedAt, now)
                        .SetProperty(u => u.UpdatedDate, now),
                    cancellationToken);
        }
        finally
        {
            ForgetCachedSession(userId);
        }
    }

    public void ForgetCachedSession(Guid userId) => _cache.Remove(CacheKey(userId));

    private async Task<UserSessionSnapshot?> GetSnapshotAsync(Guid userId, CancellationToken cancellationToken)
    {
        var key = CacheKey(userId);
        if (_cache.TryGetValue(key, out UserSessionSnapshot? cached))
        {
            return cached;
        }

        var snapshot = await _dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new UserSessionSnapshot(u.CompanyId, u.IsActive, u.SessionVersion, u.Role))
            .FirstOrDefaultAsync(cancellationToken);

        if (_options.SessionCacheSeconds > 0)
        {
            _cache.Set(key, snapshot, TimeSpan.FromSeconds(_options.SessionCacheSeconds));
        }

        return snapshot;
    }

    private sealed record UserSessionSnapshot(Guid CompanyId, bool IsActive, int SessionVersion, UserRole Role);
}
