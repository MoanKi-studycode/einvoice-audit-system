using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Common.Interfaces;

public sealed record RefreshRequestContext(string? IpAddress, string? UserAgent);

public interface IUserSessionService
{
    Task<bool> IsAccessTokenSessionValidAsync(
        Guid userId,
        Guid companyId,
        int sessionVersion,
        UserRole? role,
        CancellationToken cancellationToken = default);

    Task<bool> TryConsumeRefreshTokenAsync(
        RefreshTokenClaims claims,
        RefreshRotation? rotation = null,
        RefreshRequestContext? context = null,
        CancellationToken cancellationToken = default);

    Task<RefreshRotation?> FindGraceRotationAsync(
        RefreshTokenClaims claims,
        RefreshRequestContext context,
        CancellationToken cancellationToken = default);

    Task RevokeAllSessionsAsync(Guid userId, CancellationToken cancellationToken = default);

    void ForgetCachedSession(Guid userId);
}
