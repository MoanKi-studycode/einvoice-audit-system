using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public sealed class SessionSecurityIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string AdminEmail = "admin@local.test";
    private const string AdminPassword = "ChangeMe@123";

    private readonly ApiWebApplicationFactory _factory;

    public SessionSecurityIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Parallel_Refresh_With_The_Same_Token_Should_Succeed_Once_And_Revoke_Every_Session()
    {
        var user = await AuthTestUsers.CreateAsync(_factory, UserRole.ACCOUNTANT, "race");
        try
        {
            using var client = _factory.CreateClient();
            var login = await LoginAsync(client, user.Email, AuthTestUsers.Password);

            using var gate = new SemaphoreSlim(0);
            var attempts = Enumerable.Range(0, 2)
                .Select(_ => Task.Run(async () =>
                {
                    using var parallelClient = _factory.CreateClient();
                    using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
                    request.Headers.Add("Cookie", login.RefreshCookie);
                    await gate.WaitAsync();
                    var response = await parallelClient.SendAsync(request);
                    return (response.StatusCode, Body: await response.Content.ReadAsStringAsync(), Cookie: TryReadRefreshCookie(response));
                }))
                .ToArray();
            gate.Release(attempts.Length);
            var results = await Task.WhenAll(attempts);

            results.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
            var rejected = results.Single(r => r.StatusCode != HttpStatusCode.OK);
            rejected.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            ErrorCode(rejected.Body).Should().Be("REFRESH_TOKEN_REUSED");

            var winner = results.Single(r => r.StatusCode == HttpStatusCode.OK);
            var winnerAccessToken = JsonDocument.Parse(winner.Body).RootElement.GetProperty("accessToken").GetString()!;

            var meWithWinnerToken = await GetWithBearerAsync(client, "/api/v1/auth/me", winnerAccessToken);
            meWithWinnerToken.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            ErrorCode(await meWithWinnerToken.Content.ReadAsStringAsync()).Should().Be("SESSION_REVOKED");

            var meWithLoginToken = await GetWithBearerAsync(client, "/api/v1/auth/me", login.AccessToken);
            meWithLoginToken.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            using var winnerRefresh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
            winnerRefresh.Headers.Add("Cookie", winner.Cookie!);
            var winnerRefreshResponse = await client.SendAsync(winnerRefresh);
            winnerRefreshResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            ErrorCode(await winnerRefreshResponse.Content.ReadAsStringAsync()).Should().Be("SESSION_REVOKED");

            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
            stored.SessionVersion.Should().Be(1);
            stored.SessionsRevokedAt.Should().NotBeNull();
            (await db.AuditLogs.AsNoTracking().CountAsync(a => a.UserId == user.Id && a.Action == "REFRESH_TOKEN_REUSE"))
                .Should().Be(1);

            (await LoginAsync(client, user.Email, AuthTestUsers.Password)).AccessToken.Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            await AuthTestUsers.PurgeAsync(_factory, user.Id);
        }
    }

    [IntegrationFact]
    public async Task Refresh_Token_Consumption_Should_Be_Atomic_Under_Concurrent_Database_Writers()
    {
        var user = await AuthTestUsers.CreateAsync(_factory, UserRole.ACCOUNTANT, "atomic");
        try
        {
            RefreshTokenClaims claims;
            using (var scope = _factory.Services.CreateScope())
            {
                var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
                claims = jwt.ValidateRefreshToken(jwt.GenerateRefreshToken(user).Token)!;
            }

            using var gate = new SemaphoreSlim(0);
            var consumers = Enumerable.Range(0, 25)
                .Select(_ => Task.Run(async () =>
                {
                    using var scope = _factory.Services.CreateScope();
                    var sessions = scope.ServiceProvider.GetRequiredService<IUserSessionService>();
                    await gate.WaitAsync();
                    return await sessions.TryConsumeRefreshTokenAsync(claims);
                }))
                .ToArray();
            gate.Release(consumers.Length);
            var outcomes = await Task.WhenAll(consumers);

            outcomes.Count(consumed => consumed).Should().Be(1);
        }
        finally
        {
            await AuthTestUsers.PurgeAsync(_factory, user.Id);
        }
    }

    [IntegrationFact]
    public async Task Repeated_Failed_Logins_Should_Lock_The_Account_With_Rfc7807_429_In_Vietnamese()
    {
        var user = await AuthTestUsers.CreateAsync(_factory, UserRole.ACCOUNTANT, "brute");
        var unknownEmail = $"ghost-{Guid.NewGuid():N}@local.test";
        try
        {
            using var client = _factory.CreateClient();

            for (var attempt = 1; attempt <= 5; attempt++)
            {
                var failed = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, $"Wrong@{attempt}"));
                failed.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                ErrorCode(await failed.Content.ReadAsStringAsync()).Should().Be("INVALID_CREDENTIALS");
            }

            var locked = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, "Wrong@6"));
            await AssertLockedAsync(locked);

            var correctPasswordWhileLocked = await client.PostAsJsonAsync(
                "/api/v1/auth/login",
                new LoginRequest(user.Email.ToUpperInvariant(), AuthTestUsers.Password));
            await AssertLockedAsync(correctPasswordWhileLocked);

            for (var attempt = 1; attempt <= 5; attempt++)
            {
                (await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(unknownEmail, "Wrong@123")))
                    .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            }

            await AssertLockedAsync(await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(unknownEmail, "Wrong@123")));

            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var key = PostgresLoginThrottleService.AccountIpKey(user.Email, null);
            var row = await db.LoginThrottles.AsNoTracking().SingleAsync(x => x.ThrottleKey == key);
            row.FailureCount.Should().Be(5);
            row.LockedUntil.Should().BeAfter(DateTimeOffset.UtcNow.AddMinutes(14));
        }
        finally
        {
            using (var scope = _factory.Services.CreateScope())
            {
                var throttle = scope.ServiceProvider.GetRequiredService<ILoginThrottleService>();
                await throttle.ResetAsync(user.Email, null);
                await throttle.ResetAsync(unknownEmail, null);
            }

            await AuthTestUsers.PurgeAsync(_factory, user.Id);
        }
    }

    [IntegrationFact]
    public async Task Successful_Login_Should_Clear_Earlier_Failures()
    {
        var user = await AuthTestUsers.CreateAsync(_factory, UserRole.ACCOUNTANT, "reset");
        try
        {
            using var client = _factory.CreateClient();
            for (var round = 0; round < 2; round++)
            {
                for (var attempt = 0; attempt < 4; attempt++)
                {
                    (await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, "Wrong@123")))
                        .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                }

                await LoginAsync(client, user.Email, AuthTestUsers.Password);
            }

            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var keys = new[]
            {
                PostgresLoginThrottleService.AccountKey(user.Email),
                PostgresLoginThrottleService.AccountIpKey(user.Email, null)
            };
            (await db.LoginThrottles.AsNoTracking().AnyAsync(x => keys.Contains(x.ThrottleKey))).Should().BeFalse();
        }
        finally
        {
            await AuthTestUsers.PurgeAsync(_factory, user.Id);
        }
    }

    [IntegrationFact]
    public async Task Locking_An_Account_Should_Reject_Its_Existing_Access_And_Refresh_Tokens_Immediately()
    {
        var user = await AuthTestUsers.CreateAsync(_factory, UserRole.ACCOUNTANT, "lock");
        try
        {
            using var client = _factory.CreateClient();
            var session = await LoginAsync(client, user.Email, AuthTestUsers.Password);
            (await GetWithBearerAsync(client, "/api/v1/auth/me", session.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);

            var adminToken = (await LoginAsync(client, AdminEmail, AdminPassword)).AccessToken;
            var lockResponse = await SendWithBearerAsync(
                client,
                HttpMethod.Patch,
                $"/api/v1/admin/users/{user.Id}",
                adminToken,
                new UpdateUserRequest(null, null, false, null));
            lockResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            var afterLock = await GetWithBearerAsync(client, "/api/v1/auth/me", session.AccessToken);
            afterLock.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            afterLock.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
            ErrorCode(await afterLock.Content.ReadAsStringAsync()).Should().Be("SESSION_REVOKED");

            using var refresh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
            refresh.Headers.Add("Cookie", session.RefreshCookie);
            var refreshResponse = await client.SendAsync(refresh);
            refreshResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            ErrorCode(await refreshResponse.Content.ReadAsStringAsync()).Should().Be("USER_INACTIVE");

            (await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, AuthTestUsers.Password)))
                .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
            stored.IsActive.Should().BeFalse();
            stored.SessionVersion.Should().Be(1);
            stored.SessionsRevokedAt.Should().NotBeNull();

            var unlockResponse = await SendWithBearerAsync(
                client,
                HttpMethod.Patch,
                $"/api/v1/admin/users/{user.Id}",
                adminToken,
                new UpdateUserRequest(null, null, true, null));
            unlockResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            (await GetWithBearerAsync(client, "/api/v1/auth/me", session.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            var freshSession = await LoginAsync(client, user.Email, AuthTestUsers.Password);
            (await GetWithBearerAsync(client, "/api/v1/auth/me", freshSession.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            await AuthTestUsers.PurgeAsync(_factory, user.Id);
        }
    }

    [IntegrationFact]
    public async Task Changing_The_Role_Should_Invalidate_Tokens_Carrying_The_Old_Role()
    {
        var user = await AuthTestUsers.CreateAsync(_factory, UserRole.ADMIN, "demote");
        try
        {
            using var client = _factory.CreateClient();
            var session = await LoginAsync(client, user.Email, AuthTestUsers.Password);
            (await GetWithBearerAsync(client, "/test-rbac/admin-only", session.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);

            var adminToken = (await LoginAsync(client, AdminEmail, AdminPassword)).AccessToken;
            (await SendWithBearerAsync(
                client,
                HttpMethod.Patch,
                $"/api/v1/admin/users/{user.Id}",
                adminToken,
                new UpdateUserRequest(null, UserRole.ACCOUNTANT, null, null))).StatusCode.Should().Be(HttpStatusCode.OK);

            var withOldRole = await GetWithBearerAsync(client, "/test-rbac/admin-only", session.AccessToken);
            withOldRole.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            ErrorCode(await withOldRole.Content.ReadAsStringAsync()).Should().Be("SESSION_REVOKED");

            var demoted = await LoginAsync(client, user.Email, AuthTestUsers.Password);
            (await GetWithBearerAsync(client, "/test-rbac/admin-only", demoted.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        finally
        {
            await AuthTestUsers.PurgeAsync(_factory, user.Id);
        }
    }

    [IntegrationFact]
    public async Task Soft_Deleting_An_Account_Should_Revoke_Its_Sessions_And_Keep_The_Row()
    {
        var user = await AuthTestUsers.CreateAsync(_factory, UserRole.OWNER, "delete");
        try
        {
            using var client = _factory.CreateClient();
            var session = await LoginAsync(client, user.Email, AuthTestUsers.Password);
            var adminToken = (await LoginAsync(client, AdminEmail, AdminPassword)).AccessToken;

            var missingReason = await SendWithBearerAsync(
                client,
                HttpMethod.Delete,
                $"/api/v1/admin/users/{user.Id}",
                adminToken,
                new DeleteUserRequest(""));
            missingReason.StatusCode.Should().Be(HttpStatusCode.BadRequest);

            var deleteResponse = await SendWithBearerAsync(
                client,
                HttpMethod.Delete,
                $"/api/v1/admin/users/{user.Id}",
                adminToken,
                new DeleteUserRequest("Nhân viên nghỉ việc"));
            deleteResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

            var afterDelete = await GetWithBearerAsync(client, "/api/v1/auth/me", session.AccessToken);
            afterDelete.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            ErrorCode(await afterDelete.Content.ReadAsStringAsync()).Should().Be("SESSION_REVOKED");

            using var refresh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
            refresh.Headers.Add("Cookie", session.RefreshCookie);
            (await client.SendAsync(refresh)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            var users = await GetWithBearerAsync(client, "/api/v1/admin/users", adminToken);
            (await users.Content.ReadAsStringAsync()).Should().NotContain(user.Email);

            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == user.Id);
            stored.Deleted.Should().BeTrue();
            stored.IsActive.Should().BeFalse();
            stored.SessionVersion.Should().Be(1);
            var userLogs = await db.AuditLogs.AsNoTracking()
                .Where(a => a.EntityType == "User" && a.EntityId == user.Id.ToString())
                .Select(a => a.PayloadJson)
                .ToListAsync();
            userLogs.Should().Contain(payload => payload != null && payload.Contains("USER_DELETE"));
        }
        finally
        {
            await AuthTestUsers.PurgeAsync(_factory, user.Id);
        }
    }

    private static async Task AssertLockedAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.RetryAfter.Should().NotBeNull();
        response.Headers.RetryAfter!.Delta!.Value.TotalSeconds.Should().BeInRange(1, 15 * 60);

        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        root.GetProperty("status").GetInt32().Should().Be(429);
        root.GetProperty("title").GetString().Should().Be("Too Many Requests");
        root.GetProperty("errorCode").GetString().Should().Be("LOGIN_TEMPORARILY_LOCKED");
        root.GetProperty("detail").GetString().Should().Contain("đăng nhập sai quá nhiều lần");
    }

    private async Task<(string AccessToken, string RefreshCookie)> LoginAsync(HttpClient client, string email, string password)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await response.Content.ReadFromJsonAsync<LoginResponse>();
        return (dto!.AccessToken, TryReadRefreshCookie(response)!);
    }

    private static string? TryReadRefreshCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies.FirstOrDefault(c => c.StartsWith("refreshToken=", StringComparison.Ordinal))?.Split(';')[0]
            : null;

    private static string? ErrorCode(string body) =>
        JsonDocument.Parse(body).RootElement.GetProperty("errorCode").GetString();

    private static Task<HttpResponseMessage> GetWithBearerAsync(HttpClient client, string url, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> SendWithBearerAsync<TBody>(
        HttpClient client,
        HttpMethod method,
        string url,
        string token,
        TBody body)
    {
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }
}

public sealed class LoginRateLimitIntegrationTests : IClassFixture<LoginRateLimitIntegrationTests.StrictRateLimitFactory>
{
    private readonly StrictRateLimitFactory _factory;

    public LoginRateLimitIntegrationTests(StrictRateLimitFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Login_And_Refresh_Should_Be_Rate_Limited_Per_Client_Ip_With_Rfc7807_429()
    {
        var emails = Enumerable.Range(0, 3).Select(_ => $"flood-{Guid.NewGuid():N}@local.test").ToArray();
        try
        {
            using var client = _factory.CreateClient();
            foreach (var email in emails)
            {
                (await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, "Wrong@123")))
                    .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            }

            var limited = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(emails[0], "Wrong@123"));
            await AssertRateLimitedAsync(limited);

            for (var attempt = 0; attempt < 2; attempt++)
            {
                (await client.PostAsync("/api/v1/auth/refresh", null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            }

            await AssertRateLimitedAsync(await client.PostAsync("/api/v1/auth/refresh", null));
            (await client.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            using var scope = _factory.Services.CreateScope();
            var throttle = scope.ServiceProvider.GetRequiredService<ILoginThrottleService>();
            foreach (var email in emails)
            {
                await throttle.ResetAsync(email, null);
            }
        }
    }

    private static async Task AssertRateLimitedAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.RetryAfter!.Delta!.Value.TotalSeconds.Should().BeInRange(1, 60);

        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        root.GetProperty("status").GetInt32().Should().Be(429);
        root.GetProperty("errorCode").GetString().Should().Be("RATE_LIMITED");
        root.GetProperty("detail").GetString().Should().Contain("Vui lòng thử lại sau");
    }

    public sealed class StrictRateLimitFactory : ApiWebApplicationFactory
    {
        protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration() =>
            new Dictionary<string, string?>
            {
                ["AUTH_LOGIN_RATE_LIMIT_PER_MINUTE"] = "3",
                ["AUTH_REFRESH_RATE_LIMIT_PER_MINUTE"] = "2"
            };
    }
}
