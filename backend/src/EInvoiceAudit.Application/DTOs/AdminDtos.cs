using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.DTOs;

public sealed record CompanySettingsDto(
    decimal RoundingTolerance,
    decimal PriceSpikeThresholdPct,
    IReadOnlyList<int> CertExpiryAlertDays,
    bool MaskSensitiveFieldsForOwner = true,
    string? VatMethod = null,
    bool VatMethodConfigured = false);

public sealed record CompanyProfileDto(
    Guid Id,
    string Name,
    string TaxCode,
    string? LegacyTaxCode,
    string? Address,
    CompanySettingsDto Settings,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record UpdateCompanyRequest(
    string Name,
    string TaxCode,
    string? LegacyTaxCode,
    string? Address,
    CompanySettingsDto Settings);

public sealed record UserDto(
    Guid Id,
    Guid CompanyId,
    string Email,
    string FullName,
    string Role,
    bool IsActive,
    DateTimeOffset CreatedAt);

public sealed record CreateUserRequest(
    string Email,
    string Password,
    string FullName,
    UserRole Role);

public sealed record UpdateUserRequest(
    string? FullName,
    UserRole? Role,
    bool? IsActive,
    string? Password);

public sealed record DeleteUserRequest(string Reason);

public sealed record AuditLogDto(
    long Id,
    Guid CompanyId,
    Guid? UserId,
    string? UserEmail,
    string Action,
    string EntityType,
    string? EntityId,
    string? PayloadJson,
    string? IpAddress,
    DateTimeOffset CreatedAt);

public sealed record AuditLogListQuery(
    string? Action = null,
    Guid? UserId = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    int Page = 1,
    int PageSize = 50);

public sealed record AuditLogListResponse(
    IReadOnlyList<AuditLogDto> Items,
    int TotalCount,
    int Page,
    int PageSize);
