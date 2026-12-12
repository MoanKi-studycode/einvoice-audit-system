using System.Security.Cryptography;
using System.Text;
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
        RefreshRotation? rotation = null,
        RefreshRequestContext? context = null,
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
        var replacedByJti = rotation?.Jti;
        var replacementIssuedAt = rotation?.IssuedAtUtc.ToUniversalTime();
        var replacementExpiresAt = rotation?.ExpiresAtUtc.ToUniversalTime();
        var fingerprint = rotation is null ? null : Fingerprint(context);

        var inserted = await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO revoked_refresh_tokens (jti, user_id, expires_at, revoked_at, replaced_by_jti, replacement_issued_at, replacement_expires_at, consumer_fingerprint) VALUES ({jti}, {userId}, {expiresAt}, {now}, {replacedByJti}, {replacementIssuedAt}, {replacementExpiresAt}, {fingerprint}) ON CONFLICT (jti) DO NOTHING",
            cancellationToken);

        return inserted == 1;
    }

    public async Task<RefreshRotation?> FindGraceRotationAsync(
        RefreshTokenClaims claims,
        RefreshRequestContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claims);
        ArgumentNullException.ThrowIfNull(context);

        var fingerprint = Fingerprint(context);
        if (_options.RefreshReuseGraceSeconds <= 0 || fingerprint is null || string.IsNullOrWhiteSpace(claims.Jti))
        {
            return null;
        }

        var now = _timeProvider.GetUtcNow();
        var graceStartedAfter = now.AddSeconds(-_options.RefreshReuseGraceSeconds);
        var jti = claims.Jti.Trim();

        var consumed = await _dbContext.RevokedRefreshTokens
            .AsNoTracking()
            .Where(t => t.Jti == jti && t.UserId == claims.UserId)
            .Select(t => new
            {
                t.RevokedAt,
                t.ReplacedByJti,
                t.ReplacementIssuedAt,
                t.ReplacementExpiresAt,
                t.ConsumerFingerprint
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (consumed is null ||
            consumed.ReplacedByJti is null ||
            consumed.ReplacementIssuedAt is null ||
            consumed.ReplacementExpiresAt is null ||
            consumed.ReplacementExpiresAt <= now ||
            consumed.RevokedAt <= graceStartedAfter ||
            consumed.RevokedAt > now ||
            !string.Equals(consumed.ConsumerFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return null;
        }

        var replacementAlreadyUsed = await _dbContext.RevokedRefreshTokens
            .AsNoTracking()
            .AnyAsync(t => t.Jti == consumed.ReplacedByJti, cancellationToken);

        return replacementAlreadyUsed
            ? null
            : new RefreshRotation(consumed.ReplacedByJti, consumed.ReplacementIssuedAt.Value, consumed.ReplacementExpiresAt.Value);
    }

    public static string? Fingerprint(RefreshRequestContext? context)
    {
        var ipAddress = context?.IpAddress?.Trim();
        if (string.IsNullOrEmpty(ipAddress))
        {
            return null;
        }

        var material = $"{ipAddress}\n{context!.UserAgent?.Trim() ?? string.Empty}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material))).ToLowerInvariant();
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
