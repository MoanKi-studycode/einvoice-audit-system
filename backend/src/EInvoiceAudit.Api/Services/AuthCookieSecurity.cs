using Microsoft.Extensions.Options;

namespace EInvoiceAudit.Api.Services;

public sealed class AuthCookieOptions
{
    public const string SecureConfigurationKey = "AUTH_COOKIE_SECURE";

    public bool Secure { get; set; } = true;

    public static bool ParseSecure(string? configuredValue) =>
        !bool.TryParse(configuredValue?.Trim(), out var secure) || secure;
}

public sealed class AuthCookieSecurityStartupCheck : IHostedService
{
    private readonly AuthCookieOptions _options;
    private readonly ILogger<AuthCookieSecurityStartupCheck> _logger;

    public AuthCookieSecurityStartupCheck(
        IOptions<AuthCookieOptions> options,
        ILogger<AuthCookieSecurityStartupCheck> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.Secure)
        {
            _logger.LogWarning(
                "SECURITY: {Key}=false - the refresh token cookie is sent without the Secure flag and can travel over plain HTTP. "
                + "Use this only for an internal LAN deployment without TLS; put a TLS-terminating proxy in front and set {Key}=true for any other deployment.",
                AuthCookieOptions.SecureConfigurationKey,
                AuthCookieOptions.SecureConfigurationKey);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
