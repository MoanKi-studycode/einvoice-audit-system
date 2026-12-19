using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Features.Admin;

public interface IAdminService
{
    Task<CompanyProfileDto> GetCompanyAsync(CancellationToken cancellationToken = default);

    Task<CompanyProfileDto> UpdateCompanyAsync(UpdateCompanyRequest request, CancellationToken cancellationToken = default);

    Task<RiskThresholdsDto> GetRiskThresholdsAsync(CancellationToken cancellationToken = default);

    Task<RiskThresholdsDto> UpdateRiskThresholdsAsync(UpdateRiskThresholdsRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UserDto>> ListUsersAsync(CancellationToken cancellationToken = default);

    Task<UserDto> CreateUserAsync(CreateUserRequest request, CancellationToken cancellationToken = default);

    Task<UserDto> UpdateUserAsync(Guid userId, UpdateUserRequest request, CancellationToken cancellationToken = default);

    Task DeleteUserAsync(Guid userId, DeleteUserRequest request, CancellationToken cancellationToken = default);

    Task<AuditLogListResponse> ListAuditLogsAsync(AuditLogListQuery query, CancellationToken cancellationToken = default);
}
