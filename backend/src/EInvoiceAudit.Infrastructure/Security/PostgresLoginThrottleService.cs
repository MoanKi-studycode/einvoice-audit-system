using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace EInvoiceAudit.Infrastructure.Security;

public sealed class PostgresLoginThrottleService : ILoginThrottleService
{
    private const string AccountPrefix = "acct:";
    private const string AccountIpPrefix = "acip:";
    private static readonly TimeSpan StaleRowRetention = TimeSpan.FromDays(1);

    private const string RegisterFailureSql = """
        INSERT INTO login_throttles (throttle_key, failure_count, window_started_at, locked_until, updated_at)
        VALUES (@key, 1, @now, CASE WHEN 1 >= @max_failures THEN @locked_until ELSE NULL END, @now)
        ON CONFLICT (throttle_key) DO UPDATE SET
            failure_count = CASE
                WHEN login_throttles.window_started_at <= @window_start THEN 1
                ELSE login_throttles.failure_count + 1
            END,
            window_started_at = CASE
                WHEN login_throttles.window_started_at <= @window_start THEN @now
                ELSE login_throttles.window_started_at
            END,
            locked_until = CASE
                WHEN (CASE
                        WHEN login_throttles.window_started_at <= @window_start THEN 1
                        ELSE login_throttles.failure_count + 1
                     END) >= @max_failures THEN @locked_until
                WHEN login_throttles.locked_until > @now THEN login_throttles.locked_until
                ELSE NULL
            END,
            updated_at = @now
        RETURNING locked_until
        """;

    private readonly AppDbContext _dbContext;
    private readonly TimeProvider _timeProvider;
    private readonly LoginProtectionOptions _options;
    private readonly ILogger<PostgresLoginThrottleService> _logger;

    public PostgresLoginThrottleService(
        AppDbContext dbContext,
        TimeProvider timeProvider,
        IOptions<LoginProtectionOptions> options,
        ILogger<PostgresLoginThrottleService> logger)
    {
        _dbContext = dbContext;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    public static string AccountKey(string normalizedEmail) => AccountPrefix + Hash(normalizedEmail);

    public static string AccountIpKey(string normalizedEmail, string? ipAddress) =>
        AccountIpPrefix + Hash($"{normalizedEmail}\n{NormalizeIp(ipAddress)}");

    public async Task<LoginLockout> GetLockoutAsync(
        string normalizedEmail,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var keys = Keys(normalizedEmail, ipAddress);

        var lockedUntil = await _dbContext.LoginThrottles
            .AsNoTracking()
            .Where(x => keys.Contains(x.ThrottleKey) && x.LockedUntil != null && x.LockedUntil > now)
            .MaxAsync(x => x.LockedUntil, cancellationToken);

        return ToLockout(lockedUntil, now);
    }

    public async Task<LoginLockout> RegisterFailureAsync(
        string normalizedEmail,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var windowStart = now.AddMinutes(-_options.FailureWindowMinutes);
        var lockedUntilIfExceeded = now.AddMinutes(_options.LockoutMinutes);

        var accountIpLock = await UpsertFailureAsync(
            AccountIpKey(normalizedEmail, ipAddress),
            _options.MaxFailuresPerAccountAndIp,
            now,
            windowStart,
            lockedUntilIfExceeded,
            cancellationToken);

        var accountLock = await UpsertFailureAsync(
            AccountKey(normalizedEmail),
            _options.MaxFailuresPerAccount,
            now,
            windowStart,
            lockedUntilIfExceeded,
            cancellationToken);

        await _dbContext.LoginThrottles
            .Where(x => x.UpdatedAt < now - StaleRowRetention && (x.LockedUntil == null || x.LockedUntil < now))
            .ExecuteDeleteAsync(cancellationToken);

        var lockout = ToLockout(Max(accountIpLock, accountLock), now);
        if (lockout.IsLocked)
        {
            _logger.LogWarning(
                "Login temporarily locked for {RetryAfterSeconds}s after repeated failures (ip {IpAddress}).",
                lockout.RetryAfterSeconds,
                NormalizeIp(ipAddress));
        }

        return lockout;
    }

    public async Task ResetAsync(
        string normalizedEmail,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var keys = Keys(normalizedEmail, ipAddress);
        await _dbContext.LoginThrottles
            .Where(x => keys.Contains(x.ThrottleKey))
            .ExecuteDeleteAsync(cancellationToken);
    }

    private async Task<DateTimeOffset?> UpsertFailureAsync(
        string key,
        int maxFailures,
        DateTimeOffset now,
        DateTimeOffset windowStart,
        DateTimeOffset lockedUntil,
        CancellationToken cancellationToken)
    {
        var connection = _dbContext.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = RegisterFailureSql;
            command.Transaction = _dbContext.Database.CurrentTransaction?.GetDbTransaction();
            AddParameter(command, "key", NpgsqlDbType.Varchar, key);
            AddParameter(command, "max_failures", NpgsqlDbType.Integer, maxFailures);
            AddParameter(command, "now", NpgsqlDbType.TimestampTz, now.ToUniversalTime());
            AddParameter(command, "window_start", NpgsqlDbType.TimestampTz, windowStart.ToUniversalTime());
            AddParameter(command, "locked_until", NpgsqlDbType.TimestampTz, lockedUntil.ToUniversalTime());

            var result = await command.ExecuteScalarAsync(cancellationToken);
            return result is DateTime dateTime
                ? new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc))
                : result as DateTimeOffset?;
        }
        finally
        {
            if (openedHere)
            {
                await connection.CloseAsync();
            }
        }
    }

    private static void AddParameter(DbCommand command, string name, NpgsqlDbType type, object value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, type) { Value = value });
    }

    private static string[] Keys(string normalizedEmail, string? ipAddress) =>
        new[] { AccountKey(normalizedEmail), AccountIpKey(normalizedEmail, ipAddress) };

    private static DateTimeOffset? Max(DateTimeOffset? first, DateTimeOffset? second) =>
        first is null ? second : second is null ? first : (first > second ? first : second);

    private static LoginLockout ToLockout(DateTimeOffset? lockedUntil, DateTimeOffset now)
    {
        if (lockedUntil is not { } until || until <= now)
        {
            return LoginLockout.None;
        }

        return new LoginLockout(true, (int)Math.Ceiling((until - now).TotalSeconds));
    }

    private static string NormalizeIp(string? ipAddress) =>
        string.IsNullOrWhiteSpace(ipAddress) ? "unknown" : ipAddress.Trim();

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.Trim().ToLowerInvariant()))).ToLowerInvariant();
}
