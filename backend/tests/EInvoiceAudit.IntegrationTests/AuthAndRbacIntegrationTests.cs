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

    [Fact]
    public async Task Login_Refresh_And_Logout_Flow_Should_Work_With_HttpOnly_Cookie_And_AuditLog()
    {
        using var client = _factory.CreateClient();

        // 1. Login with seeded admin
        var loginResponse = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("admin@local.test", "ChangeMe@123"));

        loginResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var loginDto = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        loginDto.Should().NotBeNull();
        loginDto!.AccessToken.Should().NotBeNullOrWhiteSpace();
        loginDto.ExpiresIn.Should().Be(1800);
        loginDto.User.Role.Should().Be("ADMIN");

        // Verify Set-Cookie security attributes
        loginResponse.Headers.TryGetValues("Set-Cookie", out var setCookies).Should().BeTrue();
        var refreshCookieHeader = setCookies!.First(c => c.StartsWith("refreshToken=", StringComparison.Ordinal));
        refreshCookieHeader.ToLowerInvariant().Should().Contain("httponly");
        refreshCookieHeader.ToLowerInvariant().Should().Contain("secure");
        refreshCookieHeader.ToLowerInvariant().Should().Contain("samesite=strict");

        var firstRefreshCookie = refreshCookieHeader.Split(';')[0];

        // Verify LOGIN audit_logs row was written
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hasLoginLog = await db.AuditLogs
                .AnyAsync(a => a.UserId == loginDto.User.Id && a.Action == "LOGIN" && a.EntityType == "User");
            hasLoginLog.Should().BeTrue();
        }

        // 2. Refresh using cookie -> returns new access token and rotates refresh cookie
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

        // 3. Reusing old rotated refresh token MUST return 401 ProblemDetails
        using var replayReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        replayReq.Headers.Add("Cookie", firstRefreshCookie);
        var replayResponse = await client.SendAsync(replayReq);
        replayResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        replayResponse.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

        // 4. Logout revokes the second refresh token -> 204 No Content
        using var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logoutReq.Headers.Add("Cookie", secondRefreshCookie);
        var logoutResponse = await client.SendAsync(logoutReq);
        logoutResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // 5. Refresh after logout MUST fail with 401
        using var afterLogoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        afterLogoutReq.Headers.Add("Cookie", secondRefreshCookie);
        var afterLogoutResponse = await client.SendAsync(afterLogoutReq);
        afterLogoutResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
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

    [Fact]
    public async Task Rbac_Policies_Should_Enforce_Admin_Accountant_And_Owner_Permissions()
    {
        using var client = _factory.CreateClient();

        // Unauthenticated request -> 401 ProblemDetails
        var unauthResponse = await client.GetAsync("/api/v1/auth/me");
        unauthResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        unauthResponse.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

        // Create temporary ACCOUNTANT and OWNER users in DB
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
                var company = await db.Companies.FirstAsync();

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

            // ADMIN: allowed everywhere
            (await GetWithBearerAsync(client, "/api/v1/auth/me", adminToken)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await GetWithBearerAsync(client, "/test-rbac/admin-only", adminToken)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await GetWithBearerAsync(client, "/test-rbac/accountant-or-admin", adminToken)).StatusCode.Should().Be(HttpStatusCode.OK);

            // ACCOUNTANT: allowed on me + accountant-or-admin, forbidden on admin-only
            (await GetWithBearerAsync(client, "/api/v1/auth/me", accountantToken)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await GetWithBearerAsync(client, "/test-rbac/accountant-or-admin", accountantToken)).StatusCode.Should().Be(HttpStatusCode.OK);
            var acctAdminResp = await GetWithBearerAsync(client, "/test-rbac/admin-only", accountantToken);
            acctAdminResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            acctAdminResp.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

            // OWNER: allowed on me, forbidden on accountant-or-admin & admin-only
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

    [Fact]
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
}
