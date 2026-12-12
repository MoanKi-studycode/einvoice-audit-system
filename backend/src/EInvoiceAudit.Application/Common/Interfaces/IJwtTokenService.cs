using EInvoiceAudit.Domain.Entities;

namespace EInvoiceAudit.Application.Common.Interfaces;

public sealed record AccessTokenResult(string Token, int ExpiresInSeconds);

public sealed record RefreshTokenResult(string Token, string Jti, DateTimeOffset ExpiresAtUtc);

public sealed record RefreshTokenClaims(Guid UserId, Guid CompanyId, string Jti, DateTimeOffset ExpiresAtUtc, int SessionVersion);

public interface IJwtTokenService
{
    AccessTokenResult GenerateAccessToken(User user);
    RefreshTokenResult GenerateRefreshToken(User user);
    RefreshTokenClaims? ValidateRefreshToken(string refreshToken);
    Task RevokeRefreshTokenAsync(
        string jti,
        Guid userId,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default);
    Task<bool> IsRefreshTokenRevokedAsync(
        string jti,
        CancellationToken cancellationToken = default);
}
