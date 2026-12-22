using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.Common.Validation;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Admin;

public sealed class AdminService : IAdminService
{
    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IAuditLogService _auditLogService;
    private readonly IValidator<UpdateCompanyRequest> _updateCompanyValidator;
    private readonly IValidator<UpdateRiskThresholdsRequest> _updateRiskThresholdsValidator;
    private readonly IValidator<CreateUserRequest> _createUserValidator;
    private readonly IValidator<UpdateUserRequest> _updateUserValidator;
    private readonly IValidator<DeleteUserRequest> _deleteUserValidator;
    private readonly IUserSessionService _userSessions;

    public AdminService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        IPasswordHasher passwordHasher,
        IAuditLogService auditLogService,
        IValidator<UpdateCompanyRequest> updateCompanyValidator,
        IValidator<UpdateRiskThresholdsRequest> updateRiskThresholdsValidator,
        IValidator<CreateUserRequest> createUserValidator,
        IValidator<UpdateUserRequest> updateUserValidator,
        IValidator<DeleteUserRequest> deleteUserValidator,
        IUserSessionService userSessions)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _passwordHasher = passwordHasher;
        _auditLogService = auditLogService;
        _updateCompanyValidator = updateCompanyValidator;
        _updateRiskThresholdsValidator = updateRiskThresholdsValidator;
        _createUserValidator = createUserValidator;
        _updateUserValidator = updateUserValidator;
        _deleteUserValidator = deleteUserValidator;
        _userSessions = userSessions;
    }

    public async Task<CompanyProfileDto> GetCompanyAsync(CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();

        var company = await _dbContext.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
            ?? throw new NotFoundException("Company profile was not found.", "COMPANY_NOT_FOUND");

        return MapCompany(company);
    }

    public async Task<CompanyProfileDto> UpdateCompanyAsync(
        UpdateCompanyRequest request,
        CancellationToken cancellationToken = default)
    {
        await ValidationHelper.ValidateAndThrowDomainAsync(_updateCompanyValidator, request, cancellationToken);

        var (companyId, actorId) = RequireAuthenticatedContext();

        var company = await _dbContext.Companies
            .FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
            ?? throw new NotFoundException("Company profile was not found.", "COMPANY_NOT_FOUND");

        var saved = CompanySettings.Parse(company.SettingsJson);
        var settings = new CompanySettings(
            RoundingTolerance: request.Settings.RoundingTolerance,
            PriceSpikeThresholdPct: request.Settings.PriceSpikeThresholdPct,
            CertExpiryAlertDays: request.Settings.CertExpiryAlertDays,
            MaskSensitiveFieldsForOwner: request.Settings.MaskSensitiveFieldsForOwner)
        {
            Risk = saved.Risk,
            VatMethod = CompanySettings.TryParseVatMethod(request.Settings.VatMethod) ?? saved.VatMethod
        };

        company.Name = request.Name.Trim();
        company.TaxCode = TaxCodeNormalizer.Normalize(request.TaxCode)!;
        company.LegacyTaxCode = string.IsNullOrWhiteSpace(request.LegacyTaxCode)
            ? null
            : TaxCodeNormalizer.Normalize(request.LegacyTaxCode);
        company.Address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim();
        company.SettingsJson = settings.ToJson();

        await _dbContext.SaveChangesAsync(cancellationToken);

        await _auditLogService.WriteAsync(
            companyId,
            actorId,
            "CONFIG_UPDATE",
            "Company",
            company.Id.ToString(),
            new
            {
                name = company.Name,
                taxCode = company.TaxCode,
                legacyTaxCode = company.LegacyTaxCode,
                settings
            },
            _currentUser.IpAddress,
            cancellationToken);

        return MapCompany(company);
    }

    public async Task<RiskThresholdsDto> GetRiskThresholdsAsync(CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();
        var company = await _dbContext.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
            ?? throw new NotFoundException("Company profile was not found.", "COMPANY_NOT_FOUND");

        return RiskThresholdsDto.From(CompanySettings.Parse(company.SettingsJson).Risk);
    }

    public async Task<RiskThresholdsDto> UpdateRiskThresholdsAsync(
        UpdateRiskThresholdsRequest request,
        CancellationToken cancellationToken = default)
    {
        await ValidationHelper.ValidateAndThrowDomainAsync(_updateRiskThresholdsValidator, request, cancellationToken);

        var (companyId, actorId) = RequireAuthenticatedContext();
        var company = await _dbContext.Companies
            .FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
            ?? throw new NotFoundException("Company profile was not found.", "COMPANY_NOT_FOUND");

        var settings = CompanySettings.Parse(company.SettingsJson);
        var before = RiskThresholdsDto.From(settings.Risk);
        var risk = new RiskSettings
        {
            CashlessThresholdVnd = request.CashlessThresholdVnd!.Value,
            WorkingWeek = request.WorkingWeek!.Value,
            PublicHolidays = request.PublicHolidays!.Distinct().Order().ToArray(),
            ReplacedAdjustedRatioThresholdPct = request.ReplacedAdjustedRatioThresholdPct!.Value,
            OfficeHoursStart = request.OfficeHoursStart!.Value,
            OfficeHoursEnd = request.OfficeHoursEnd!.Value,
            OffHoursRatioThresholdPct = request.OffHoursRatioThresholdPct!.Value
        };
        var after = RiskThresholdsDto.From(risk);
        company.SettingsJson = (settings with { Risk = risk }).ToJson();
        await _dbContext.SaveChangesAsync(cancellationToken);

        await _auditLogService.WriteAsync(
            companyId,
            actorId,
            "CONFIG_UPDATE",
            "Company",
            company.Id.ToString(),
            new { setting = "riskThresholds", before, after },
            _currentUser.IpAddress,
            cancellationToken);

        return after;
    }

    public async Task<IReadOnlyList<UserDto>> ListUsersAsync(CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();

        var users = await _dbContext.Users
            .AsNoTracking()
            .Where(u => u.CompanyId == companyId && !u.IsSystemAccount)
            .OrderBy(u => u.CreatedDate)
            .ToListAsync(cancellationToken);

        return users.Select(MapUser).ToList();
    }

    public async Task<UserDto> CreateUserAsync(CreateUserRequest request, CancellationToken cancellationToken = default)
    {
        await ValidationHelper.ValidateAndThrowDomainAsync(_createUserValidator, request, cancellationToken);

        var (companyId, actorId) = RequireAuthenticatedContext();
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();

        var emailExists = await _dbContext.Users
            .AsNoTracking()
            .AnyAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);

        if (emailExists)
        {
            throw new DomainException("DUPLICATE_EMAIL", $"A user with email '{normalizedEmail}' already exists.", 409);
        }

        var user = new User
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Email = normalizedEmail,
            PasswordHash = _passwordHasher.Hash(request.Password),
            FullName = request.FullName.Trim(),
            Role = request.Role,
            IsActive = true,
        };

        _dbContext.Users.Add(user);
        await _dbContext.SaveChangesAsync(cancellationToken);

        await _auditLogService.WriteAsync(
            companyId,
            actorId,
            "CONFIG_UPDATE",
            "User",
            user.Id.ToString(),
            new { action = "USER_CREATE", email = user.Email, role = user.Role.ToString() },
            _currentUser.IpAddress,
            cancellationToken);

        return MapUser(user);
    }

    public async Task<UserDto> UpdateUserAsync(
        Guid userId,
        UpdateUserRequest request,
        CancellationToken cancellationToken = default)
    {
        await ValidationHelper.ValidateAndThrowDomainAsync(_updateUserValidator, request, cancellationToken);

        var (companyId, actorId) = RequireAuthenticatedContext();

        var user = await _dbContext.Users
            .FirstOrDefaultAsync(u => u.Id == userId && u.CompanyId == companyId && !u.IsSystemAccount, cancellationToken)
            ?? throw new NotFoundException($"User '{userId}' was not found.", "USER_NOT_FOUND");

        if (user.Id == actorId)
        {
            if (request.IsActive == false)
            {
                throw new DomainException("CANNOT_DEACTIVATE_SELF", "You cannot deactivate your own admin account.", 400);
            }

            if (request.Role.HasValue && request.Role.Value != UserRole.ADMIN)
            {
                throw new DomainException("CANNOT_DEMOTE_SELF", "You cannot remove ADMIN role from your own account.", 400);
            }
        }

        var deactivated = request.IsActive == false && user.IsActive;
        var roleChanged = request.Role.HasValue && request.Role.Value != user.Role;
        var passwordChanged = !string.IsNullOrEmpty(request.Password);
        var revokeSessions = deactivated || roleChanged || passwordChanged;

        if (!string.IsNullOrWhiteSpace(request.FullName))
        {
            user.FullName = request.FullName.Trim();
        }

        if (request.Role.HasValue)
        {
            user.Role = request.Role.Value;
        }

        if (request.IsActive.HasValue)
        {
            user.IsActive = request.IsActive.Value;
        }

        if (!string.IsNullOrEmpty(request.Password))
        {
            user.PasswordHash = _passwordHasher.Hash(request.Password);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        if (revokeSessions)
        {
            await _userSessions.RevokeAllSessionsAsync(user.Id, cancellationToken);
        }
        else
        {
            _userSessions.ForgetCachedSession(user.Id);
        }

        await _auditLogService.WriteAsync(
            companyId,
            actorId,
            "CONFIG_UPDATE",
            "User",
            user.Id.ToString(),
            new
            {
                action = "USER_UPDATE",
                email = user.Email,
                role = user.Role.ToString(),
                isActive = user.IsActive,
                passwordChanged,
                sessionsRevoked = revokeSessions
            },
            _currentUser.IpAddress,
            cancellationToken);

        return MapUser(user);
    }

    public async Task DeleteUserAsync(
        Guid userId,
        DeleteUserRequest request,
        CancellationToken cancellationToken = default)
    {
        await ValidationHelper.ValidateAndThrowDomainAsync(_deleteUserValidator, request, cancellationToken);

        var (companyId, actorId) = RequireAuthenticatedContext();
        if (userId == actorId)
        {
            throw new DomainException("CANNOT_DELETE_SELF", "You cannot delete your own admin account.", 400);
        }

        var user = await _dbContext.Users
            .FirstOrDefaultAsync(u => u.Id == userId && u.CompanyId == companyId && !u.IsSystemAccount, cancellationToken)
            ?? throw new NotFoundException($"User '{userId}' was not found.", "USER_NOT_FOUND");

        user.IsActive = false;
        user.MarkDeleted();
        await _dbContext.SaveChangesAsync(cancellationToken);

        await _userSessions.RevokeAllSessionsAsync(user.Id, cancellationToken);

        await _auditLogService.WriteAsync(
            companyId,
            actorId,
            "CONFIG_UPDATE",
            "User",
            user.Id.ToString(),
            new
            {
                action = "USER_DELETE",
                email = user.Email,
                role = user.Role.ToString(),
                reason = request.Reason.Trim(),
                sessionsRevoked = true
            },
            _currentUser.IpAddress,
            cancellationToken);
    }

    public async Task<AuditLogListResponse> ListAuditLogsAsync(
        AuditLogListQuery query,
        CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);

        var baseQuery = _dbContext.AuditLogs
            .AsNoTracking()
            .Where(l => l.CompanyId == companyId);

        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            var normalizedAction = query.Action.Trim().ToUpperInvariant();
            baseQuery = baseQuery.Where(l => l.Action == normalizedAction);
        }

        if (query.UserId.HasValue)
        {
            baseQuery = baseQuery.Where(l => l.UserId == query.UserId.Value);
        }

        if (query.FromDate.HasValue)
        {
            var fromUtc = new DateTimeOffset(query.FromDate.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            baseQuery = baseQuery.Where(l => l.CreatedAt >= fromUtc);
        }

        if (query.ToDate.HasValue)
        {
            var toExclusiveUtc = new DateTimeOffset(query.ToDate.Value.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            baseQuery = baseQuery.Where(l => l.CreatedAt < toExclusiveUtc);
        }

        var totalCount = await baseQuery.CountAsync(cancellationToken);

        var logs = await baseQuery
            .OrderByDescending(l => l.CreatedAt)
            .ThenByDescending(l => l.Id)
            .Skip(Paging.Offset(page, pageSize))
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var userIds = logs.Where(l => l.UserId.HasValue).Select(l => l.UserId!.Value).Distinct().ToList();
        var userEmailMap = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _dbContext.Users
                .AsNoTracking()
                .Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.Email, cancellationToken);

        var items = logs.Select(l => new AuditLogDto(
            Id: l.Id,
            CompanyId: l.CompanyId,
            UserId: l.UserId,
            UserEmail: l.UserId.HasValue && userEmailMap.TryGetValue(l.UserId.Value, out var email) ? email : null,
            Action: l.Action,
            EntityType: l.EntityType,
            EntityId: l.EntityId,
            PayloadJson: l.PayloadJson,
            IpAddress: l.IpAddress,
            CreatedAt: l.CreatedAt)).ToList();

        return new AuditLogListResponse(items, totalCount, page, pageSize);
    }

    private static CompanyProfileDto MapCompany(Company company)
    {
        var settings = CompanySettings.Parse(company.SettingsJson);
        return new CompanyProfileDto(
            Id: company.Id,
            Name: company.Name,
            TaxCode: company.TaxCode,
            LegacyTaxCode: company.LegacyTaxCode,
            Address: company.Address,
            Settings: new CompanySettingsDto(
                RoundingTolerance: settings.RoundingTolerance,
                PriceSpikeThresholdPct: settings.PriceSpikeThresholdPct,
                CertExpiryAlertDays: settings.EffectiveCertExpiryAlertDays,
                MaskSensitiveFieldsForOwner: settings.MaskSensitiveFieldsForOwner,
                VatMethod: settings.EffectiveVatMethod.ToString(),
                VatMethodConfigured: settings.VatMethod.HasValue),
            CreatedAt: company.CreatedDate,
            UpdatedAt: company.UpdatedDate ?? company.CreatedDate);
    }

    private static UserDto MapUser(User user) => new(
        Id: user.Id,
        CompanyId: user.CompanyId,
        Email: user.Email,
        FullName: user.FullName,
        Role: user.Role.ToString(),
        IsActive: user.IsActive,
        CreatedAt: user.CreatedDate);

    private (Guid CompanyId, Guid UserId) RequireAuthenticatedContext()
    {
        if (!_currentUser.IsAuthenticated || !_currentUser.CompanyId.HasValue || !_currentUser.UserId.HasValue)
        {
            throw new UnauthorizedDomainException("Authenticated user context is required.");
        }

        return (_currentUser.CompanyId.Value, _currentUser.UserId.Value);
    }
}
