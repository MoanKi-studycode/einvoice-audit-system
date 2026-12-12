namespace EInvoiceAudit.Application.Common.Interfaces;

public sealed record LoginLockout(bool IsLocked, int RetryAfterSeconds)
{
    public static readonly LoginLockout None = new(false, 0);
}

public interface ILoginThrottleService
{
    Task<LoginLockout> GetLockoutAsync(string normalizedEmail, string? ipAddress, CancellationToken cancellationToken = default);

    Task<LoginLockout> RegisterFailureAsync(string normalizedEmail, string? ipAddress, CancellationToken cancellationToken = default);

    Task ResetAsync(string normalizedEmail, string? ipAddress, CancellationToken cancellationToken = default);
}
