using EInvoiceAudit.Application.Common.Security;
using Microsoft.Extensions.Configuration;

namespace EInvoiceAudit.Infrastructure.Security;

public static class LoginProtectionOptionsSetup
{
    public const int MaxRefreshReuseGraceSeconds = 30;

    public static void Bind(LoginProtectionOptions options, IConfiguration configuration)
    {
        options.MaxFailuresPerAccountAndIp = ReadPositive(configuration, "AUTH_MAX_FAILED_LOGINS_PER_ACCOUNT_IP", options.MaxFailuresPerAccountAndIp);
        options.MaxFailuresPerAccount = ReadPositive(configuration, "AUTH_MAX_FAILED_LOGINS_PER_ACCOUNT", options.MaxFailuresPerAccount);
        options.FailureWindowMinutes = ReadPositive(configuration, "AUTH_FAILED_LOGIN_WINDOW_MINUTES", options.FailureWindowMinutes);
        options.LockoutMinutes = ReadPositive(configuration, "AUTH_LOGIN_LOCKOUT_MINUTES", options.LockoutMinutes);
        options.LoginRequestsPerMinutePerIp = ReadPositive(configuration, "AUTH_LOGIN_RATE_LIMIT_PER_MINUTE", options.LoginRequestsPerMinutePerIp);
        options.RefreshRequestsPerMinutePerIp = ReadPositive(configuration, "AUTH_REFRESH_RATE_LIMIT_PER_MINUTE", options.RefreshRequestsPerMinutePerIp);
        options.SessionCacheSeconds = ReadNonNegative(configuration, "AUTH_SESSION_CACHE_SECONDS", options.SessionCacheSeconds);
        options.RefreshReuseGraceSeconds = ReadNonNegative(configuration, "AUTH_REFRESH_REUSE_GRACE_SECONDS", options.RefreshReuseGraceSeconds);
        if (options.RefreshReuseGraceSeconds > MaxRefreshReuseGraceSeconds)
        {
            throw new InvalidOperationException(
                $"AUTH_REFRESH_REUSE_GRACE_SECONDS must not exceed {MaxRefreshReuseGraceSeconds} seconds.");
        }
    }

    private static int ReadPositive(IConfiguration configuration, string key, int fallback)
    {
        var raw = configuration[key];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        return int.TryParse(raw.Trim(), out var value) && value > 0
            ? value
            : throw new InvalidOperationException($"{key} must be a positive integer.");
    }

    private static int ReadNonNegative(IConfiguration configuration, string key, int fallback)
    {
        var raw = configuration[key];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        return int.TryParse(raw.Trim(), out var value) && value >= 0
            ? value
            : throw new InvalidOperationException($"{key} must be zero or a positive integer.");
    }
}
