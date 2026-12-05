using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Exceptions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Auth;

public sealed class AuthService : IAuthService
{
    private readonly IAppDbContext _dbContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IJwtTokenService _jwtTokenService;
    private readonly IAuditLogService _auditLogService;
    private readonly IValidator<LoginRequest> _loginValidator;

    public AuthService(
        IAppDbContext dbContext,
        IPasswordHasher passwordHasher,
        IJwtTokenService jwtTokenService,
        IAuditLogService auditLogService,
        IValidator<LoginRequest> loginValidator)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
        _jwtTokenService = jwtTokenService;
        _auditLogService = auditLogService;
        _loginValidator = loginValidator;
    }

    public async Task<AuthLoginResult> LoginAsync(
        LoginRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var validation = await _loginValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            var errors = validation.Errors
                .GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());

            throw new DomainException(
                errorCode: "VALIDATION_ERROR",
                message: "One or more validation errors occurred.",
                statusCode: 400,
                errors: errors);
        }

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var user = await _dbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);

        if (user is null || !user.IsActive || !_passwordHasher.Verify(request.Password, user.PasswordHash))
        {
            throw new UnauthorizedDomainException("Invalid email or password.", "INVALID_CREDENTIALS");
        }

        var accessToken = _jwtTokenService.GenerateAccessToken(user);
        var refreshToken = _jwtTokenService.GenerateRefreshToken(user);

        await _auditLogService.WriteAsync(
            companyId: user.CompanyId,
            userId: user.Id,
            action: "LOGIN",
            entityType: "User",
            entityId: user.Id.ToString(),
            payload: new { email = user.Email, role = user.Role.ToString() },
            ipAddress: ipAddress,
            cancellationToken: cancellationToken);

        var response = new LoginResponse(
            AccessToken: accessToken.Token,
            ExpiresIn: accessToken.ExpiresInSeconds,
            User: new AuthenticatedUserDto(user.Id, user.FullName, user.Role.ToString()));

        return new AuthLoginResult(response, refreshToken.Token, refreshToken.ExpiresAtUtc);
    }

    public async Task<AuthRefreshResult> RefreshAsync(
        string? refreshToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            throw new UnauthorizedDomainException("Refresh token is missing.", "REFRESH_TOKEN_MISSING");
        }

        var claims = _jwtTokenService.ValidateRefreshToken(refreshToken);
        if (claims is null || await _jwtTokenService.IsRefreshTokenRevokedAsync(claims.Jti, cancellationToken))
        {
            throw new UnauthorizedDomainException("Refresh token is expired or revoked.", "INVALID_REFRESH_TOKEN");
        }

        var user = await _dbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == claims.UserId && u.CompanyId == claims.CompanyId, cancellationToken);

        if (user is null || !user.IsActive)
        {
            throw new UnauthorizedDomainException("User account is inactive or no longer exists.", "USER_INACTIVE");
        }

        // Rotate refresh token: revoke previous jti and issue fresh access + refresh tokens
        await _jwtTokenService.RevokeRefreshTokenAsync(
            claims.Jti,
            claims.UserId,
            claims.ExpiresAtUtc,
            cancellationToken);

        var newAccessToken = _jwtTokenService.GenerateAccessToken(user);
        var newRefreshToken = _jwtTokenService.GenerateRefreshToken(user);

        return new AuthRefreshResult(
            Response: new RefreshResponse(newAccessToken.Token, newAccessToken.ExpiresInSeconds),
            RefreshToken: newRefreshToken.Token,
            RefreshExpiresAtUtc: newRefreshToken.ExpiresAtUtc);
    }

    public async Task LogoutAsync(string? refreshToken, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            var claims = _jwtTokenService.ValidateRefreshToken(refreshToken);
            if (claims is not null)
            {
                await _jwtTokenService.RevokeRefreshTokenAsync(
                    claims.Jti,
                    claims.UserId,
                    claims.ExpiresAtUtc,
                    cancellationToken);
            }
        }
    }
}
