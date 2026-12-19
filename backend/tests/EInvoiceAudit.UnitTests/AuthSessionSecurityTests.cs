using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Admin;
using EInvoiceAudit.Application.Features.Auth;
using EInvoiceAudit.Application.Validators;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public sealed class AuthSessionSecurityTests
{
    private const string Password = "Secret@123";

    private static readonly PasswordHasher Hasher = new();
    private static readonly string PasswordHash = Hasher.Hash(Password);

    private readonly string _databaseName = $"auth-sessions-{Guid.NewGuid():N}";
    private readonly Guid _companyId = Guid.NewGuid();
    private readonly FakeLoginThrottle _throttle = new();
    private readonly FakeUserSessions _sessions = new();
    private readonly RecordingAuditLog _auditLog = new();

    [Fact]
    public async Task Login_Should_Return_429_Without_Checking_Credentials_While_Locked()
    {
        await using var db = CreateContext();
        await SeedUserAsync(db, "locked@local.test");
        _throttle.Lockout = new LoginLockout(true, 600);
        var service = CreateAuthService(db);

        var act = () => service.LoginAsync(new LoginRequest("Locked@Local.Test", Password), "10.0.0.5");

        var error = (await act.Should().ThrowAsync<TooManyRequestsDomainException>()).Which;
        error.StatusCode.Should().Be(429);
        error.ErrorCode.Should().Be("LOGIN_TEMPORARILY_LOCKED");
        error.RetryAfterSeconds.Should().Be(600);
        error.Message.Should().Contain("thử lại sau khoảng 10 phút");
        error.Message.Should().NotContain("locked@local.test");
        _throttle.Failures.Should().BeEmpty();
        _throttle.Resets.Should().BeEmpty();
        _throttle.LockoutQueries.Should().ContainSingle().Which.Should().Be(("locked@local.test", "10.0.0.5"));
    }

    [Fact]
    public async Task Failed_Logins_Should_Be_Counted_The_Same_Way_For_Known_Unknown_And_Inactive_Accounts()
    {
        await using var db = CreateContext();
        await SeedUserAsync(db, "known@local.test");
        await SeedUserAsync(db, "inactive@local.test", isActive: false);
        var service = CreateAuthService(db);

        var attempts = new[]
        {
            new LoginRequest("known@local.test", "Wrong@123"),
            new LoginRequest("nobody@local.test", Password),
            new LoginRequest("inactive@local.test", Password)
        };

        foreach (var attempt in attempts)
        {
            var act = () => service.LoginAsync(attempt, "10.0.0.5");
            var error = (await act.Should().ThrowAsync<UnauthorizedDomainException>()).Which;
            error.ErrorCode.Should().Be("INVALID_CREDENTIALS");
        }

        _throttle.Failures.Should().Equal(
            ("known@local.test", "10.0.0.5"),
            ("nobody@local.test", "10.0.0.5"),
            ("inactive@local.test", "10.0.0.5"));
        _throttle.Resets.Should().BeEmpty();
    }

    [Fact]
    public async Task Successful_Login_Should_Reset_Throttle_And_Embed_Current_Session_Version()
    {
        await using var db = CreateContext();
        await SeedUserAsync(db, "ok@local.test", sessionVersion: 3);
        var service = CreateAuthService(db);

        var result = await service.LoginAsync(new LoginRequest("ok@local.test", Password), "10.0.0.5");

        _throttle.Resets.Should().ContainSingle().Which.Should().Be(("ok@local.test", "10.0.0.5"));
        ReadClaim(result.Response.AccessToken, JwtTokenService.SessionVersionClaim).Should().Be("3");
        ReadClaim(result.RefreshToken, JwtTokenService.SessionVersionClaim).Should().Be("3");
    }

    [Fact]
    public async Task Refresh_Should_Rotate_A_Token_Consumed_For_The_First_Time()
    {
        await using var db = CreateContext();
        var user = await SeedUserAsync(db, "rotate@local.test", sessionVersion: 2);
        var jwt = CreateJwtService(db);
        var refresh = jwt.GenerateRefreshToken(user);
        var service = CreateAuthService(db, jwt);

        var result = await service.RefreshAsync(refresh.Token, "10.0.0.5", "Browser/1.0");

        _sessions.Consumed.Should().ContainSingle().Which.Jti.Should().Be(refresh.Jti);
        _sessions.Revoked.Should().BeEmpty();
        result.RefreshToken.Should().NotBe(refresh.Token);
        jwt.ValidateRefreshToken(result.RefreshToken)!.SessionVersion.Should().Be(2);
    }

    [Fact]
    public async Task Refresh_Should_Reject_Token_Issued_Before_Sessions_Were_Revoked()
    {
        await using var db = CreateContext();
        var user = await SeedUserAsync(db, "stale@local.test");
        var jwt = CreateJwtService(db);
        var refresh = jwt.GenerateRefreshToken(user);
        user.SessionVersion = 1;
        await db.SaveChangesAsync();
        var service = CreateAuthService(db, jwt);

        var act = () => service.RefreshAsync(refresh.Token, "10.0.0.5", "Browser/1.0");

        (await act.Should().ThrowAsync<UnauthorizedDomainException>()).Which.ErrorCode.Should().Be("SESSION_REVOKED");
        _sessions.Consumed.Should().BeEmpty();
    }

    [Fact]
    public async Task Reused_Refresh_Token_Should_Revoke_Every_Session_And_Be_Audited()
    {
        await using var db = CreateContext();
        var user = await SeedUserAsync(db, "reuse@local.test");
        var jwt = CreateJwtService(db);
        var refresh = jwt.GenerateRefreshToken(user);
        _sessions.ConsumeSucceeds = false;
        var service = CreateAuthService(db, jwt);

        var act = () => service.RefreshAsync(refresh.Token, "10.0.0.9", "Browser/1.0");

        (await act.Should().ThrowAsync<UnauthorizedDomainException>()).Which.ErrorCode.Should().Be("REFRESH_TOKEN_REUSED");
        _sessions.GraceLookups.Should().ContainSingle().Which.Jti.Should().Be(refresh.Jti);
        _sessions.Revoked.Should().ContainSingle().Which.Should().Be(user.Id);
        _auditLog.Entries.Should().ContainSingle(e =>
            e.Action == "REFRESH_TOKEN_REUSE" &&
            e.UserId == user.Id &&
            e.IpAddress == "10.0.0.9");
    }

    [Fact]
    public async Task Refresh_Should_Record_Successor_And_Request_Context_When_Consuming()
    {
        await using var db = CreateContext();
        var user = await SeedUserAsync(db, "successor@local.test");
        var jwt = CreateJwtService(db);
        var refresh = jwt.GenerateRefreshToken(user);
        var service = CreateAuthService(db, jwt);

        var result = await service.RefreshAsync(refresh.Token, "10.0.0.5", "Browser/1.0");

        var rotation = _sessions.Rotations.Should().ContainSingle().Subject;
        rotation.Should().NotBeNull();
        jwt.ValidateRefreshToken(result.RefreshToken)!.Jti.Should().Be(rotation!.Jti);
        result.RefreshExpiresAtUtc.Should().Be(rotation.ExpiresAtUtc);
        _sessions.Contexts.Should().ContainSingle().Which.Should().Be(new RefreshRequestContext("10.0.0.5", "Browser/1.0"));
        _sessions.GraceLookups.Should().BeEmpty();
    }

    [Fact]
    public async Task Refresh_Retried_Within_Grace_Window_Should_Return_The_Same_Successor_Without_Revoking()
    {
        await using var db = CreateContext();
        var user = await SeedUserAsync(db, "grace@local.test", sessionVersion: 3);
        var jwt = CreateJwtService(db);
        var refresh = jwt.GenerateRefreshToken(user);
        var successor = jwt.CreateRefreshRotation();
        _sessions.ConsumeSucceeds = false;
        _sessions.GraceRotation = successor;
        var service = CreateAuthService(db, jwt);

        var result = await service.RefreshAsync(refresh.Token, "10.0.0.5", "Browser/1.0");

        result.RefreshToken.Should().Be(jwt.GenerateRefreshToken(user, successor).Token);
        var reissued = jwt.ValidateRefreshToken(result.RefreshToken)!;
        reissued.Jti.Should().Be(successor.Jti);
        reissued.SessionVersion.Should().Be(3);
        _sessions.GraceLookups.Should().ContainSingle().Which.Jti.Should().Be(refresh.Jti);
        _sessions.Revoked.Should().BeEmpty();
        _auditLog.Entries.Should().NotContain(e => e.Action == "REFRESH_TOKEN_REUSE");
    }

    [Fact]
    public async Task Refresh_For_Inactive_Or_Deleted_Account_Should_Be_Rejected()
    {
        await using var db = CreateContext();
        var inactive = await SeedUserAsync(db, "off@local.test", isActive: false);
        var deleted = await SeedUserAsync(db, "gone@local.test", deleted: true);
        var jwt = CreateJwtService(db);
        var service = CreateAuthService(db, jwt);

        foreach (var user in new[] { inactive, deleted })
        {
            var act = () => service.RefreshAsync(jwt.GenerateRefreshToken(user).Token, null, null);
            (await act.Should().ThrowAsync<UnauthorizedDomainException>()).Which.ErrorCode.Should().Be("USER_INACTIVE");
        }

        _sessions.Consumed.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("0", 0)]
    [InlineData("7", 7)]
    [InlineData("-1", null)]
    [InlineData("abc", null)]
    public void Session_Version_Claim_Should_Default_To_Zero_And_Reject_Malformed_Values(string? raw, int? expected)
    {
        var claims = new List<Claim>();
        if (raw is not null)
        {
            claims.Add(new Claim(JwtTokenService.SessionVersionClaim, raw));
        }

        JwtTokenService.ReadSessionVersion(new ClaimsPrincipal(new ClaimsIdentity(claims))).Should().Be(expected);
    }

    [Fact]
    public async Task Access_Token_Session_Should_Be_Valid_Only_For_Active_Account_With_Matching_Version_Role_And_Company()
    {
        await using var db = CreateContext();
        var active = await SeedUserAsync(db, "active@local.test", sessionVersion: 4, role: UserRole.ACCOUNTANT);
        var inactive = await SeedUserAsync(db, "inactive@local.test", isActive: false);
        var deleted = await SeedUserAsync(db, "deleted@local.test", deleted: true);
        var sessions = CreateSessionService(db, cacheSeconds: 0);

        (await sessions.IsAccessTokenSessionValidAsync(active.Id, _companyId, 4, UserRole.ACCOUNTANT)).Should().BeTrue();
        (await sessions.IsAccessTokenSessionValidAsync(active.Id, _companyId, 3, UserRole.ACCOUNTANT)).Should().BeFalse();
        (await sessions.IsAccessTokenSessionValidAsync(active.Id, _companyId, 4, UserRole.ADMIN)).Should().BeFalse();
        (await sessions.IsAccessTokenSessionValidAsync(active.Id, Guid.NewGuid(), 4, UserRole.ACCOUNTANT)).Should().BeFalse();
        (await sessions.IsAccessTokenSessionValidAsync(inactive.Id, _companyId, 0, UserRole.ACCOUNTANT)).Should().BeFalse();
        (await sessions.IsAccessTokenSessionValidAsync(deleted.Id, _companyId, 0, UserRole.ACCOUNTANT)).Should().BeFalse();
        (await sessions.IsAccessTokenSessionValidAsync(Guid.NewGuid(), _companyId, 0, null)).Should().BeFalse();
    }

    [Fact]
    public async Task Access_Token_Session_Check_Should_Be_Served_From_Cache_Until_Evicted()
    {
        await using var db = CreateContext();
        var user = await SeedUserAsync(db, "cached@local.test", role: UserRole.ACCOUNTANT);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var sessions = CreateSessionService(db, cacheSeconds: 30, cache);

        (await sessions.IsAccessTokenSessionValidAsync(user.Id, _companyId, 0, UserRole.ACCOUNTANT)).Should().BeTrue();
        user.IsActive = false;
        await db.SaveChangesAsync();
        (await sessions.IsAccessTokenSessionValidAsync(user.Id, _companyId, 0, UserRole.ACCOUNTANT)).Should().BeTrue();

        cache.Remove(UserSessionService.CacheKey(user.Id));
        (await sessions.IsAccessTokenSessionValidAsync(user.Id, _companyId, 0, UserRole.ACCOUNTANT)).Should().BeFalse();
    }

    [Fact]
    public async Task Admin_Should_Revoke_Sessions_When_Locking_Demoting_Or_Resetting_Password_Only()
    {
        await using var db = CreateContext();
        var admin = await SeedUserAsync(db, "admin@local.test", role: UserRole.ADMIN);
        var target = await SeedUserAsync(db, "target@local.test", role: UserRole.ADMIN);
        var service = CreateAdminService(db, admin.Id);

        await service.UpdateUserAsync(target.Id, new UpdateUserRequest("Renamed", null, null, null));
        await service.UpdateUserAsync(target.Id, new UpdateUserRequest(null, UserRole.ADMIN, true, null));
        _sessions.Revoked.Should().BeEmpty();

        await service.UpdateUserAsync(target.Id, new UpdateUserRequest(null, UserRole.ACCOUNTANT, null, null));
        await service.UpdateUserAsync(target.Id, new UpdateUserRequest(null, null, null, "NewSecret@123"));
        await service.UpdateUserAsync(target.Id, new UpdateUserRequest(null, null, false, null));
        await service.UpdateUserAsync(target.Id, new UpdateUserRequest(null, null, false, null));

        _sessions.Revoked.Should().Equal(target.Id, target.Id, target.Id);
        _sessions.Forgotten.Should().Equal(target.Id, target.Id, target.Id);
        _auditLog.Entries.Count(e => e.Payload!.Contains("\"sessionsRevoked\":true")).Should().Be(3);
    }

    [Fact]
    public async Task Admin_Soft_Delete_Should_Deactivate_Mark_Deleted_And_Revoke_Sessions()
    {
        await using var db = CreateContext();
        var admin = await SeedUserAsync(db, "admin@local.test", role: UserRole.ADMIN);
        var target = await SeedUserAsync(db, "leaver@local.test");
        var service = CreateAdminService(db, admin.Id);

        await service.DeleteUserAsync(target.Id, new DeleteUserRequest("Nghỉ việc"));

        var stored = await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == target.Id);
        stored.Deleted.Should().BeTrue();
        stored.IsActive.Should().BeFalse();
        _sessions.Revoked.Should().ContainSingle().Which.Should().Be(target.Id);
        _auditLog.Entries.Should().ContainSingle(e => e.Payload!.Contains("USER_DELETE") && e.Payload.Contains("Nghỉ việc"));

        var deleteSelf = () => service.DeleteUserAsync(admin.Id, new DeleteUserRequest("x"));
        (await deleteSelf.Should().ThrowAsync<DomainException>()).Which.ErrorCode.Should().Be("CANNOT_DELETE_SELF");

        var missingReason = () => service.DeleteUserAsync(target.Id, new DeleteUserRequest(" "));
        (await missingReason.Should().ThrowAsync<DomainException>()).Which.ErrorCode.Should().Be("VALIDATION_ERROR");
    }

    [Fact]
    public void Throttle_Keys_Should_Not_Store_Email_Or_Ip_And_Should_Separate_Ips()
    {
        var account = PostgresLoginThrottleService.AccountKey("victim@local.test");
        var fromFirstIp = PostgresLoginThrottleService.AccountIpKey("victim@local.test", "10.0.0.1");
        var fromSecondIp = PostgresLoginThrottleService.AccountIpKey("victim@local.test", "10.0.0.2");

        new[] { account, fromFirstIp, fromSecondIp }.Should().OnlyContain(k => k.Length <= 80 && !k.Contains("victim") && !k.Contains("10.0.0"));
        fromFirstIp.Should().NotBe(fromSecondIp);
        PostgresLoginThrottleService.AccountKey(" Victim@Local.Test ").Should().Be(account);
    }

    [Fact]
    public void Login_Protection_Options_Should_Read_Environment_And_Reject_Invalid_Values()
    {
        var options = new LoginProtectionOptions();
        LoginProtectionOptionsSetup.Bind(options, BuildConfiguration(new()
        {
            ["AUTH_MAX_FAILED_LOGINS_PER_ACCOUNT_IP"] = "3",
            ["AUTH_LOGIN_RATE_LIMIT_PER_MINUTE"] = "7",
            ["AUTH_SESSION_CACHE_SECONDS"] = "0"
        }));

        options.MaxFailuresPerAccountAndIp.Should().Be(3);
        options.LoginRequestsPerMinutePerIp.Should().Be(7);
        options.SessionCacheSeconds.Should().Be(0);
        options.MaxFailuresPerAccount.Should().Be(20);
        options.LockoutMinutes.Should().Be(15);

        var invalid = () => LoginProtectionOptionsSetup.Bind(
            new LoginProtectionOptions(),
            BuildConfiguration(new() { ["AUTH_LOGIN_LOCKOUT_MINUTES"] = "0" }));
        invalid.Should().Throw<InvalidOperationException>().WithMessage("*AUTH_LOGIN_LOCKOUT_MINUTES*");
    }

    private static IConfiguration BuildConfiguration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static string? ReadClaim(string token, string claimType) =>
        new JwtSecurityTokenHandler().ReadJwtToken(token).Claims.FirstOrDefault(c => c.Type == claimType)?.Value;

    private AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(_databaseName).Options);

    private async Task<User> SeedUserAsync(
        AppDbContext db,
        string email,
        bool isActive = true,
        bool deleted = false,
        int sessionVersion = 0,
        UserRole role = UserRole.ACCOUNTANT)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            CompanyId = _companyId,
            Email = email,
            FullName = email,
            PasswordHash = PasswordHash,
            Role = role,
            IsActive = isActive,
            Deleted = deleted,
            SessionVersion = sessionVersion
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private static JwtTokenService CreateJwtService(IAppDbContext db) => new(
        Options.Create(new JwtOptions
        {
            Secret = "unit_test_secret_key_that_is_at_least_32_bytes_long!",
            Issuer = "EInvoiceAuditApi",
            Audience = "EInvoiceAuditWeb",
            AccessTokenMinutes = 30,
            RefreshTokenDays = 7
        }),
        db);

    private AuthService CreateAuthService(AppDbContext db, JwtTokenService? jwt = null) => new(
        db,
        Hasher,
        jwt ?? CreateJwtService(db),
        _auditLog,
        new LoginRequestValidator(),
        _throttle,
        _sessions);

    private AdminService CreateAdminService(AppDbContext db, Guid actorId) => new(
        db,
        new FixedCurrentUser(actorId, _companyId),
        Hasher,
        _auditLog,
        new UpdateCompanyRequestValidator(),
        new UpdateRiskThresholdsRequestValidator(),
        new CreateUserRequestValidator(),
        new UpdateUserRequestValidator(),
        new DeleteUserRequestValidator(),
        _sessions);

    private static UserSessionService CreateSessionService(AppDbContext db, int cacheSeconds, IMemoryCache? cache = null) => new(
        db,
        cache ?? new MemoryCache(new MemoryCacheOptions()),
        TimeProvider.System,
        Options.Create(new LoginProtectionOptions { SessionCacheSeconds = cacheSeconds }));

    private sealed class FakeLoginThrottle : ILoginThrottleService
    {
        public LoginLockout Lockout { get; set; } = LoginLockout.None;
        public List<(string Email, string? Ip)> LockoutQueries { get; } = new();
        public List<(string Email, string? Ip)> Failures { get; } = new();
        public List<(string Email, string? Ip)> Resets { get; } = new();

        public Task<LoginLockout> GetLockoutAsync(string normalizedEmail, string? ipAddress, CancellationToken cancellationToken = default)
        {
            LockoutQueries.Add((normalizedEmail, ipAddress));
            return Task.FromResult(Lockout);
        }

        public Task<LoginLockout> RegisterFailureAsync(string normalizedEmail, string? ipAddress, CancellationToken cancellationToken = default)
        {
            Failures.Add((normalizedEmail, ipAddress));
            return Task.FromResult(LoginLockout.None);
        }

        public Task ResetAsync(string normalizedEmail, string? ipAddress, CancellationToken cancellationToken = default)
        {
            Resets.Add((normalizedEmail, ipAddress));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUserSessions : IUserSessionService
    {
        public bool ConsumeSucceeds { get; set; } = true;
        public RefreshRotation? GraceRotation { get; set; }
        public List<RefreshTokenClaims> Consumed { get; } = new();
        public List<RefreshRotation?> Rotations { get; } = new();
        public List<RefreshRequestContext?> Contexts { get; } = new();
        public List<RefreshTokenClaims> GraceLookups { get; } = new();
        public List<Guid> Revoked { get; } = new();

        public Task<bool> IsAccessTokenSessionValidAsync(
            Guid userId,
            Guid companyId,
            int sessionVersion,
            UserRole? role,
            CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> TryConsumeRefreshTokenAsync(
            RefreshTokenClaims claims,
            RefreshRotation? rotation = null,
            RefreshRequestContext? context = null,
            CancellationToken cancellationToken = default)
        {
            Consumed.Add(claims);
            Rotations.Add(rotation);
            Contexts.Add(context);
            return Task.FromResult(ConsumeSucceeds);
        }

        public Task<RefreshRotation?> FindGraceRotationAsync(
            RefreshTokenClaims claims,
            RefreshRequestContext context,
            CancellationToken cancellationToken = default)
        {
            GraceLookups.Add(claims);
            return Task.FromResult(GraceRotation);
        }

        public List<Guid> Forgotten { get; } = new();

        public Task RevokeAllSessionsAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            Revoked.Add(userId);
            return Task.CompletedTask;
        }

        public void ForgetCachedSession(Guid userId) => Forgotten.Add(userId);
    }

    private sealed record AuditEntry(Guid? UserId, string Action, string? Payload, string? IpAddress);

    private sealed class RecordingAuditLog : IAuditLogService
    {
        public List<AuditEntry> Entries { get; } = new();

        public Task WriteAsync(
            Guid companyId,
            Guid? userId,
            string action,
            string entityType,
            string? entityId = null,
            object? payload = null,
            string? ipAddress = null,
            CancellationToken cancellationToken = default)
        {
            var json = payload is null ? null : System.Text.Json.JsonSerializer.Serialize(payload, new System.Text.Json.JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            Entries.Add(new AuditEntry(userId, action, json, ipAddress));
            return Task.CompletedTask;
        }
    }

    private sealed class FixedCurrentUser : ICurrentUser
    {
        public FixedCurrentUser(Guid userId, Guid companyId)
        {
            UserId = userId;
            CompanyId = companyId;
        }

        public Guid? UserId { get; }
        public Guid? CompanyId { get; }
        public string? Email => "admin@local.test";
        public UserRole? Role => UserRole.ADMIN;
        public bool IsAuthenticated => true;
        public string? IpAddress => "10.0.0.1";
    }
}
