using System.Diagnostics.CodeAnalysis;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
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
    private readonly ILoginThrottleService _loginThrottle;
    private readonly IUserSessionService _userSessions;
    private readonly Lazy<string> _decoyPasswordHash;

    public AuthService(
        IAppDbContext dbContext,
        IPasswordHasher passwordHasher,
        IJwtTokenService jwtTokenService,
        IAuditLogService auditLogService,
        IValidator<LoginRequest> loginValidator,
        ILoginThrottleService loginThrottle,
        IUserSessionService userSessions)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
        _jwtTokenService = jwtTokenService;
        _auditLogService = auditLogService;
        _loginValidator = loginValidator;
        _loginThrottle = loginThrottle;
        _userSessions = userSessions;
        _decoyPasswordHash = new Lazy<string>(() => _passwordHasher.Hash(Guid.NewGuid().ToString("N")));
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
        var lockout = await _loginThrottle.GetLockoutAsync(normalizedEmail, ipAddress, cancellationToken);
        if (lockout.IsLocked)
        {
            throw LoginLockedException(lockout);
        }

        var user = await _dbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);

        if (!IsValidLogin(user, request.Password))
        {
            await _loginThrottle.RegisterFailureAsync(normalizedEmail, ipAddress, cancellationToken);
            throw new UnauthorizedDomainException("Invalid email or password.", "INVALID_CREDENTIALS");
        }

        await _loginThrottle.ResetAsync(normalizedEmail, ipAddress, cancellationToken);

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
        string? ipAddress,
        string? userAgent,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            throw new UnauthorizedDomainException("Refresh token is missing.", "REFRESH_TOKEN_MISSING");
        }

        var claims = _jwtTokenService.ValidateRefreshToken(refreshToken)
            ?? throw new UnauthorizedDomainException("Refresh token is expired or revoked.", "INVALID_REFRESH_TOKEN");

        var user = await _dbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == claims.UserId && u.CompanyId == claims.CompanyId, cancellationToken);

        if (user is null || !user.IsActive || user.IsSystemAccount)
        {
            throw new UnauthorizedDomainException("User account is inactive or no longer exists.", "USER_INACTIVE");
        }

        if (claims.SessionVersion != user.SessionVersion)
        {
            throw new UnauthorizedDomainException("The session has been revoked. Please sign in again.", "SESSION_REVOKED");
        }

        var context = new RefreshRequestContext(ipAddress, userAgent);
        var rotation = _jwtTokenService.CreateRefreshRotation();
        if (!await _userSessions.TryConsumeRefreshTokenAsync(claims, rotation, context, cancellationToken))
        {
            rotation = await _userSessions.FindGraceRotationAsync(claims, context, cancellationToken)
                ?? await RevokeReusedRefreshTokenAsync(user, claims, ipAddress, cancellationToken);
        }

        var newAccessToken = _jwtTokenService.GenerateAccessToken(user);
        var newRefreshToken = _jwtTokenService.GenerateRefreshToken(user, rotation);

        return new AuthRefreshResult(
            Response: new RefreshResponse(newAccessToken.Token, newAccessToken.ExpiresInSeconds),
            RefreshToken: newRefreshToken.Token,
            RefreshExpiresAtUtc: newRefreshToken.ExpiresAtUtc);
    }

    private async Task<RefreshRotation> RevokeReusedRefreshTokenAsync(
        User user,
        RefreshTokenClaims claims,
        string? ipAddress,
        CancellationToken cancellationToken)
    {
        await _userSessions.RevokeAllSessionsAsync(user.Id, cancellationToken);
        await _auditLogService.WriteAsync(
            companyId: user.CompanyId,
            userId: user.Id,
            action: "REFRESH_TOKEN_REUSE",
            entityType: "User",
            entityId: user.Id.ToString(),
            payload: new { jti = claims.Jti, sessionVersion = claims.SessionVersion, sessionsRevoked = true },
            ipAddress: ipAddress,
            cancellationToken: cancellationToken);

        throw new UnauthorizedDomainException(
            "This refresh token was already used. All sessions of the account have been revoked; please sign in again.",
            "REFRESH_TOKEN_REUSED");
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

    private bool IsValidLogin([NotNullWhen(true)] User? user, string password)
    {
        if (user is null)
        {
            _passwordHasher.Verify(password, _decoyPasswordHash.Value);
            return false;
        }

        return _passwordHasher.Verify(password, user.PasswordHash) && user.IsActive && !user.IsSystemAccount;
    }

    private static TooManyRequestsDomainException LoginLockedException(LoginLockout lockout)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(lockout.RetryAfterSeconds / 60d));
        return new TooManyRequestsDomainException(
            $"Bạn đã đăng nhập sai quá nhiều lần. Vì lý do an toàn, việc đăng nhập tạm bị khóa, vui lòng thử lại sau khoảng {minutes} phút.",
            "LOGIN_TEMPORARILY_LOCKED",
            lockout.RetryAfterSeconds);
    }
}
