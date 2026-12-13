using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class AuthAndRbacIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private readonly ApiWebApplicationFactory _factory;

    public AuthAndRbacIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Login_Refresh_And_Logout_Flow_Should_Work_With_HttpOnly_Cookie_And_AuditLog()
    {
        var sessionUser = await AuthTestUsers.CreateAsync(_factory, UserRole.ADMIN, "flow");
        try
        {
            await AssertLoginRefreshLogoutFlowAsync(sessionUser);
        }
        finally
        {
            await AuthTestUsers.PurgeAsync(_factory, sessionUser.Id);
        }
    }

    private async Task AssertLoginRefreshLogoutFlowAsync(User sessionUser)
    {
        using var client = _factory.CreateClient();

        var loginResponse = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(sessionUser.Email, AuthTestUsers.Password));

        loginResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var loginDto = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        loginDto.Should().NotBeNull();
        loginDto!.AccessToken.Should().NotBeNullOrWhiteSpace();
        loginDto.ExpiresIn.Should().Be(1800);
        loginDto.User.Role.Should().Be("ADMIN");

        loginResponse.Headers.TryGetValues("Set-Cookie", out var setCookies).Should().BeTrue();
        var refreshCookieHeader = setCookies!.First(c => c.StartsWith("refreshToken=", StringComparison.Ordinal));
        refreshCookieHeader.ToLowerInvariant().Should().Contain("httponly");
        refreshCookieHeader.ToLowerInvariant().Should().Contain("secure");
        refreshCookieHeader.ToLowerInvariant().Should().Contain("samesite=strict");

        var firstRefreshCookie = refreshCookieHeader.Split(';')[0];

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hasLoginLog = await db.AuditLogs
                .AnyAsync(a => a.UserId == loginDto.User.Id && a.Action == "LOGIN" && a.EntityType == "User");
            hasLoginLog.Should().BeTrue();
        }

        using var refreshReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        refreshReq.Headers.Add("Cookie", firstRefreshCookie);
        var refreshResponse = await client.SendAsync(refreshReq);

        refreshResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var refreshDto = await refreshResponse.Content.ReadFromJsonAsync<RefreshResponse>();
        refreshDto.Should().NotBeNull();
        refreshDto!.AccessToken.Should().NotBeNullOrWhiteSpace();
        refreshDto.ExpiresIn.Should().Be(1800);

        refreshResponse.Headers.TryGetValues("Set-Cookie", out var rotatedCookies).Should().BeTrue();
        var secondRefreshCookie = rotatedCookies!.First(c => c.StartsWith("refreshToken=", StringComparison.Ordinal)).Split(';')[0];
        secondRefreshCookie.Should().NotBe(firstRefreshCookie);

        using var replayReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        replayReq.Headers.Add("Cookie", firstRefreshCookie);
        var replayResponse = await client.SendAsync(replayReq);
        replayResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        replayResponse.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        JsonDocument.Parse(await replayResponse.Content.ReadAsStringAsync())
            .RootElement.GetProperty("errorCode").GetString().Should().Be("REFRESH_TOKEN_REUSED");

        using var rotatedAfterReuseReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        rotatedAfterReuseReq.Headers.Add("Cookie", secondRefreshCookie);
        var rotatedAfterReuseResponse = await client.SendAsync(rotatedAfterReuseReq);
        rotatedAfterReuseResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        JsonDocument.Parse(await rotatedAfterReuseResponse.Content.ReadAsStringAsync())
            .RootElement.GetProperty("errorCode").GetString().Should().Be("SESSION_REVOKED");

        using var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logoutReq.Headers.Add("Cookie", secondRefreshCookie);
        var logoutResponse = await client.SendAsync(logoutReq);
        logoutResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var afterLogoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        afterLogoutReq.Headers.Add("Cookie", secondRefreshCookie);
        var afterLogoutResponse = await client.SendAsync(afterLogoutReq);
        afterLogoutResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [IntegrationFact]
    public async Task RevokedRefreshToken_Should_Persist_In_PostgreSQL_Across_Backend_Restart_And_Prune_Expired()
    {
        string? revokedJti = null;
        string? secondRevokedJti = null;
        var expiredJti = $"expired-{Guid.NewGuid():N}";
        var sessionUser = await AuthTestUsers.CreateAsync(_factory, UserRole.ADMIN, "restart");

        try
        {
            string refreshCookie;
            Guid userId;

            using (var clientBeforeRestart = _factory.CreateClient())
            {
                var loginResponse = await clientBeforeRestart.PostAsJsonAsync(
                    "/api/v1/auth/login",
                    new LoginRequest(sessionUser.Email, AuthTestUsers.Password));
                loginResponse.StatusCode.Should().Be(HttpStatusCode.OK);
                var loginDto = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
                loginDto.Should().NotBeNull();
                userId = loginDto!.User.Id;

                loginResponse.Headers.TryGetValues("Set-Cookie", out var setCookies).Should().BeTrue();
                refreshCookie = setCookies!.First(c => c.StartsWith("refreshToken=", StringComparison.Ordinal)).Split(';')[0];
                revokedJti = ExtractJtiFromRefreshCookie(refreshCookie);

                using var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
                logoutReq.Headers.Add("Cookie", refreshCookie);
                var logoutResp = await clientBeforeRestart.SendAsync(logoutReq);
                logoutResp.StatusCode.Should().Be(HttpStatusCode.NoContent);
            }

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var persisted = await db.RevokedRefreshTokens
                    .AsNoTracking()
                    .FirstOrDefaultAsync(x => x.Jti == revokedJti);

                persisted.Should().NotBeNull();
                persisted!.UserId.Should().Be(userId);
                persisted.ExpiresAt.Should().BeAfter(DateTimeOffset.UtcNow);

                db.RevokedRefreshTokens.Add(new RevokedRefreshToken
                {
                    Jti = expiredJti,
                    UserId = userId,
                    ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-10),
                    RevokedAt = DateTimeOffset.UtcNow.AddHours(-1)
                });
                await db.SaveChangesAsync();
            }

            using var restartedFactory = new ApiWebApplicationFactory();
            using var clientAfterRestart = restartedFactory.CreateClient();

            using var replayAfterRestartReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
            replayAfterRestartReq.Headers.Add("Cookie", refreshCookie);
            var replayAfterRestartResp = await clientAfterRestart.SendAsync(replayAfterRestartReq);
            replayAfterRestartResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            replayAfterRestartResp.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

            var problemDoc = JsonDocument.Parse(await replayAfterRestartResp.Content.ReadAsStringAsync());
            problemDoc.RootElement.GetProperty("errorCode").GetString().Should().Be("REFRESH_TOKEN_REUSED");

            var secondLoginResp = await clientAfterRestart.PostAsJsonAsync(
                "/api/v1/auth/login",
                new LoginRequest(sessionUser.Email, AuthTestUsers.Password));
            secondLoginResp.StatusCode.Should().Be(HttpStatusCode.OK);
            secondLoginResp.Headers.TryGetValues("Set-Cookie", out var secondSetCookies).Should().BeTrue();
            var secondRefreshCookie = secondSetCookies!.First(c => c.StartsWith("refreshToken=", StringComparison.Ordinal)).Split(';')[0];
            secondRevokedJti = ExtractJtiFromRefreshCookie(secondRefreshCookie);

            using var secondLogoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
            secondLogoutReq.Headers.Add("Cookie", secondRefreshCookie);
            var secondLogoutResp = await clientAfterRestart.SendAsync(secondLogoutReq);
            secondLogoutResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

            using (var scope = restartedFactory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                (await db.RevokedRefreshTokens.AsNoTracking().AnyAsync(x => x.Jti == expiredJti)).Should().BeFalse();
                (await db.RevokedRefreshTokens.AsNoTracking().AnyAsync(x => x.Jti == revokedJti)).Should().BeTrue();
                (await db.RevokedRefreshTokens.AsNoTracking().AnyAsync(x => x.Jti == secondRevokedJti)).Should().BeTrue();
            }
        }
        finally
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cleanupJtis = new[] { revokedJti, secondRevokedJti, expiredJti }
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToArray();
            var rows = await db.RevokedRefreshTokens
                .Where(x => cleanupJtis.Contains(x.Jti))
                .ToListAsync();
            if (rows.Count > 0)
            {
                db.RevokedRefreshTokens.RemoveRange(rows);
                await db.SaveChangesAsync();
            }

            await AuthTestUsers.PurgeAsync(_factory, sessionUser.Id);
        }
    }

    [IntegrationFact]
    public async Task Login_With_Invalid_Password_Should_Return_401_ProblemDetails()
    {
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("admin@local.test", "WrongPassword!"));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("status").GetInt32().Should().Be(401);
        doc.RootElement.GetProperty("errorCode").GetString().Should().Be("INVALID_CREDENTIALS");
    }

    [IntegrationFact]
    public async Task Rbac_Policies_Should_Enforce_Admin_Accountant_And_Owner_Permissions()
    {
        using var client = _factory.CreateClient();

        var unauthResponse = await client.GetAsync("/api/v1/auth/me");
        unauthResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        unauthResponse.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

        Guid accountantId = Guid.Empty;
        Guid ownerId = Guid.Empty;
        string accountantEmail = $"acct-{Guid.NewGuid():N}@local.test";
        string ownerEmail = $"owner-{Guid.NewGuid():N}@local.test";

        try
        {
            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
                var seededAdmin = await db.Users.FirstAsync(u => u.Email == "admin@local.test");
                var company = await db.Companies.FirstAsync(c => c.Id == seededAdmin.CompanyId);

                var accountant = new User
                {
                    CompanyId = company.Id,
                    Email = accountantEmail,
                    PasswordHash = hasher.Hash("Secret@123"),
                    FullName = "Test Accountant",
                    Role = UserRole.ACCOUNTANT,
                    IsActive = true
                };
                var owner = new User
                {
                    CompanyId = company.Id,
                    Email = ownerEmail,
                    PasswordHash = hasher.Hash("Secret@123"),
                    FullName = "Test Owner",
                    Role = UserRole.OWNER,
                    IsActive = true
                };

                db.Users.AddRange(accountant, owner);
                await db.SaveChangesAsync();
                accountantId = accountant.Id;
                ownerId = owner.Id;
            }

            var adminToken = await LoginAndGetAccessTokenAsync(client, "admin@local.test", "ChangeMe@123");
            var accountantToken = await LoginAndGetAccessTokenAsync(client, accountantEmail, "Secret@123");
            var ownerToken = await LoginAndGetAccessTokenAsync(client, ownerEmail, "Secret@123");

            (await GetWithBearerAsync(client, "/api/v1/auth/me", adminToken)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await GetWithBearerAsync(client, "/test-rbac/admin-only", adminToken)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await GetWithBearerAsync(client, "/test-rbac/accountant-or-admin", adminToken)).StatusCode.Should().Be(HttpStatusCode.OK);

            (await GetWithBearerAsync(client, "/api/v1/auth/me", accountantToken)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await GetWithBearerAsync(client, "/test-rbac/accountant-or-admin", accountantToken)).StatusCode.Should().Be(HttpStatusCode.OK);
            var acctAdminResp = await GetWithBearerAsync(client, "/test-rbac/admin-only", accountantToken);
            acctAdminResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            acctAdminResp.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

            (await GetWithBearerAsync(client, "/api/v1/auth/me", ownerToken)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await GetWithBearerAsync(client, "/test-rbac/accountant-or-admin", ownerToken)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await GetWithBearerAsync(client, "/test-rbac/admin-only", ownerToken)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        finally
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var logs = await db.AuditLogs
                .Where(a => a.UserId == accountantId || a.UserId == ownerId)
                .ToListAsync();
            db.AuditLogs.RemoveRange(logs);
            var users = await db.Users
                .Where(u => u.Id == accountantId || u.Id == ownerId)
                .ToListAsync();
            db.Users.RemoveRange(users);
            await db.SaveChangesAsync();
        }
    }

    [IntegrationFact]
    public async Task GlobalExceptionMiddleware_Should_Return_RFC7807_ProblemDetails_For_DomainException()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/test-errors/duplicate");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("status").GetInt32().Should().Be(409);
        doc.RootElement.GetProperty("errorCode").GetString().Should().Be("DUPLICATE_INVOICE");
        doc.RootElement.GetProperty("title").GetString().Should().Be("Conflict");
    }

    private static async Task<string> LoginAndGetAccessTokenAsync(HttpClient client, string email, string password)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<LoginResponse>();
        return dto!.AccessToken;
    }

    private static Task<HttpResponseMessage> GetWithBearerAsync(HttpClient client, string url, string token)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(req);
    }

    private static string ExtractJtiFromRefreshCookie(string cookiePair)
    {
        var separatorIndex = cookiePair.IndexOf('=');
        separatorIndex.Should().BeGreaterThan(0);
        var rawToken = cookiePair[(separatorIndex + 1)..];
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(rawToken);
        return jwt.Claims.First(c => c.Type == JwtRegisteredClaimNames.Jti).Value;
    }
}
