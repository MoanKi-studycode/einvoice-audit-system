using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Common.Interfaces;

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
        CancellationToken cancellationToken = default);

    Task RevokeAllSessionsAsync(Guid userId, CancellationToken cancellationToken = default);

    void ForgetCachedSession(Guid userId);
}
