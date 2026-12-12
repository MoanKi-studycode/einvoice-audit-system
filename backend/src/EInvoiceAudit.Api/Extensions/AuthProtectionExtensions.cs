using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Threading.RateLimiting;
using EInvoiceAudit.Application.Common.Security;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.Api.Extensions;

public static class AuthProtectionExtensions
{
    public const string LoginRateLimitPolicy = "auth-login";
    public const string RefreshRateLimitPolicy = "auth-refresh";

    public static IServiceCollection AddAuthProtection(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ForwardedHeadersOptions>(options => ConfigureForwardedHeaders(options, configuration));

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(LoginRateLimitPolicy, context => CreateIpPartition(
                context,
                LoginRateLimitPolicy,
                protection => protection.LoginRequestsPerMinutePerIp));
            options.AddPolicy(RefreshRateLimitPolicy, context => CreateIpPartition(
                context,
                RefreshRateLimitPolicy,
                protection => protection.RefreshRequestsPerMinutePerIp));
            options.OnRejected = WriteRateLimitedProblemAsync;
        });

        return services;
    }

    private static RateLimitPartition<string> CreateIpPartition(
        HttpContext context,
        string policyName,
        Func<LoginProtectionOptions, int> permitsSelector)
    {
        var protection = context.RequestServices.GetRequiredService<IOptions<LoginProtectionOptions>>().Value;
        var permits = permitsSelector(protection);
        var partitionKey = $"{policyName}:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    }

    private static async ValueTask WriteRateLimitedProblemAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var retryAfterSeconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
            : 60;

        var response = context.HttpContext.Response;
        response.StatusCode = StatusCodes.Status429TooManyRequests;
        response.ContentType = "application/problem+json";
        response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);

        var body = JsonSerializer.Serialize(new
        {
            type = "https://httpstatuses.com/429",
            title = "Too Many Requests",
            status = StatusCodes.Status429TooManyRequests,
            detail = $"Bạn đã gửi quá nhiều yêu cầu đăng nhập trong thời gian ngắn. Vui lòng thử lại sau {retryAfterSeconds} giây.",
            errorCode = "RATE_LIMITED"
        });
        await response.WriteAsync(body, cancellationToken);
    }

    private static void ConfigureForwardedHeaders(ForwardedHeadersOptions options, IConfiguration configuration)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;

        foreach (var raw in SplitList(configuration["TRUSTED_PROXIES"]))
        {
            if (!IPAddress.TryParse(raw, out var address))
            {
                throw new InvalidOperationException($"TRUSTED_PROXIES contains an invalid IP address '{raw}'.");
            }

            options.KnownProxies.Add(address);
        }

        foreach (var raw in SplitList(configuration["TRUSTED_PROXY_NETWORKS"]))
        {
            var parts = raw.Split('/', 2);
            if (parts.Length != 2 ||
                !IPAddress.TryParse(parts[0], out var prefix) ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefixLength) ||
                prefixLength < 0 ||
                prefixLength > (prefix.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 128 : 32))
            {
                throw new InvalidOperationException($"TRUSTED_PROXY_NETWORKS contains an invalid CIDR '{raw}'.");
            }

            options.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(prefix, prefixLength));
        }
    }

    private static IEnumerable<string> SplitList(string? raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? Array.Empty<string>()
            : raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
