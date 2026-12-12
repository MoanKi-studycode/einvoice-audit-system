using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Features.Auth;

public sealed record AuthLoginResult(
    LoginResponse Response,
    string RefreshToken,
    DateTimeOffset RefreshExpiresAtUtc);

public sealed record AuthRefreshResult(
    RefreshResponse Response,
    string RefreshToken,
    DateTimeOffset RefreshExpiresAtUtc);

public interface IAuthService
{
    Task<AuthLoginResult> LoginAsync(
        LoginRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default);

    Task<AuthRefreshResult> RefreshAsync(
        string? refreshToken,
        string? ipAddress,
        string? userAgent,
        CancellationToken cancellationToken = default);

    Task LogoutAsync(
        string? refreshToken,
        CancellationToken cancellationToken = default);
}
