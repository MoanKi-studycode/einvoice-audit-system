using EInvoiceAudit.Domain.Entities;

namespace EInvoiceAudit.Application.Common.Interfaces;

public sealed record AccessTokenResult(string Token, int ExpiresInSeconds);

public sealed record RefreshTokenResult(string Token, string Jti, DateTimeOffset ExpiresAtUtc);

public sealed record RefreshTokenClaims(Guid UserId, Guid CompanyId, string Jti, DateTimeOffset ExpiresAtUtc);

public interface IJwtTokenService
{
    AccessTokenResult GenerateAccessToken(User user);
    RefreshTokenResult GenerateRefreshToken(User user);
    RefreshTokenClaims? ValidateRefreshToken(string refreshToken);
    void RevokeRefreshToken(string jti, DateTimeOffset expiresAtUtc);
    bool IsRefreshTokenRevoked(string jti);
}
