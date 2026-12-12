using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public sealed class RefreshGraceWindowIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string BrowserIp = "203.0.113.10";
    private const string OtherIp = "198.51.100.7";
    private const string BrowserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/131.0";

    private readonly ApiWebApplicationFactory _factory;

    public RefreshGraceWindowIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Pressing_F5_Twice_Should_Keep_The_Session_On_The_Same_Token_Chain()
    {
        var user = await AuthTestUsers.CreateAsync(_factory, UserRole.ACCOUNTANT, "f5");
        try
        {
            var loginCookie = await LoginAsync(user);

            var abandonedReload = await RefreshAsync(loginCookie, BrowserIp);
            abandonedReload.StatusCode.Should().Be(HttpStatusCode.OK);

            var secondReload = await RefreshAsync(loginCookie, BrowserIp);
            secondReload.StatusCode.Should().Be(HttpStatusCode.OK, secondReload.Body);
            secondReload.Cookie.Should().Be(abandonedReload.Cookie);
            Jti(secondReload.Cookie!).Should().NotBe(Jti(loginCookie));

            using var client = _factory.CreateClient();
            var me = await GetWithBearerAsync(client, "/api/v1/auth/me", secondReload.AccessToken!);
            me.StatusCode.Should().Be(HttpStatusCode.OK);

            var nextRotation = await RefreshAsync(secondReload.Cookie!, BrowserIp);
            nextRotation.StatusCode.Should().Be(HttpStatusCode.OK);
            nextRotation.Cookie.Should().NotBe(secondReload.Cookie);

            await AssertSessionsIntactAsync(user.Id);
        }
        finally
        {
            await AuthTestUsers.PurgeAsync(_factory, user.Id);
        }
    }

    [IntegrationFact]
    public async Task Parallel_Refreshes_From_The_Same_Browser_Should_Share_A_Single_Successor()
    {
        var user = await AuthTestUsers.CreateAsync(_factory, UserRole.ACCOUNTANT, "tabs");
        try
        {
            var loginCookie = await LoginAsync(user);

            using var gate = new SemaphoreSlim(0);
            var attempts = Enumerable.Range(0, 6)
                .Select(_ => Task.Run(async () =>
                {
                    await gate.WaitAsync();
                    return await RefreshAsync(loginCookie, BrowserIp);
                }))
                .ToArray();
            gate.Release(attempts.Length);
            var results = await Task.WhenAll(attempts);

            results.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);
            results.Select(r => Jti(r.Cookie!)).Distinct().Should().ContainSingle();

            await AssertSessionsIntactAsync(user.Id);
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.RevokedRefreshTokens.AsNoTracking().CountAsync(t => t.UserId == user.Id)).Should().Be(1);
        }
        finally
        {
            await AuthTestUsers.PurgeAsync(_factory, user.Id);
        }
    }

    [IntegrationFact]
    public async Task Replay_From_Another_Ip_Within_The_Window_Should_Revoke_Every_Session()
    {
        var user = await AuthTestUsers.CreateAsync(_factory, UserRole.ACCOUNTANT, "otherip");
        try
        {
            var loginCookie = await LoginAsync(user);
            var legitimate = await RefreshAsync(loginCookie, BrowserIp);
            legitimate.StatusCode.Should().Be(HttpStatusCode.OK);

            var replay = await RefreshAsync(loginCookie, OtherIp);

            await AssertReuseDetectedAsync(user.Id, replay, legitimate.Cookie!);
        }
        finally
        {
            await AuthTestUsers.PurgeAsync(_factory, user.Id);
        }
    }

    [IntegrationFact]
    public async Task Replay_From_Another_Browser_On_The_Same_Ip_Should_Revoke_Every_Session()
    {
        var user = await AuthTestUsers.CreateAsync(_factory, UserRole.ACCOUNTANT, "otherua");
        try
        {
            var loginCookie = await LoginAsync(user);
            var legitimate = await RefreshAsync(loginCookie, BrowserIp);
            legitimate.StatusCode.Should().Be(HttpStatusCode.OK);

            var replay = await RefreshAsync(loginCookie, BrowserIp, "python-requests/2.32");

            await AssertReuseDetectedAsync(user.Id, replay, legitimate.Cookie!);
        }
        finally
        {
            await AuthTestUsers.PurgeAsync(_factory, user.Id);
        }
    }

    [IntegrationFact]
    public async Task Replay_After_The_Grace_Window_Should_Revoke_Every_Session()
    {
        var user = await AuthTestUsers.CreateAsync(_factory, UserRole.ACCOUNTANT, "late");
        try
        {
            var loginCookie = await LoginAsync(user);
            var legitimate = await RefreshAsync(loginCookie, BrowserIp);
            legitimate.StatusCode.Should().Be(HttpStatusCode.OK);

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var consumedJti = Jti(loginCookie);
                (await db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE revoked_refresh_tokens SET revoked_at = revoked_at - INTERVAL '6 seconds' WHERE jti = {consumedJti}"))
                    .Should().Be(1);
            }

            var replay = await RefreshAsync(loginCookie, BrowserIp);

            await AssertReuseDetectedAsync(user.Id, replay, legitimate.Cookie!);
        }
        finally
        {
            await AuthTestUsers.PurgeAsync(_factory, user.Id);
        }
    }

    [IntegrationFact]
    public async Task Replaying_An_Older_Generation_Token_Should_Revoke_Every_Session_Even_Within_The_Window()
    {
        var user = await AuthTestUsers.CreateAsync(_factory, UserRole.ACCOUNTANT, "oldgen");
        try
        {
            var firstCookie = await LoginAsync(user);
            var second = await RefreshAsync(firstCookie, BrowserIp);
            second.StatusCode.Should().Be(HttpStatusCode.OK);
            var third = await RefreshAsync(second.Cookie!, BrowserIp);
            third.StatusCode.Should().Be(HttpStatusCode.OK);

            var replay = await RefreshAsync(firstCookie, BrowserIp);

            await AssertReuseDetectedAsync(user.Id, replay, third.Cookie!);
        }
        finally
        {
            await AuthTestUsers.PurgeAsync(_factory, user.Id);
        }
    }

    private async Task AssertSessionsIntactAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        stored.SessionVersion.Should().Be(0);
        stored.SessionsRevokedAt.Should().BeNull();
        (await db.AuditLogs.AsNoTracking().CountAsync(a => a.UserId == userId && a.Action == "REFRESH_TOKEN_REUSE"))
            .Should().Be(0);
    }

    private async Task AssertReuseDetectedAsync(Guid userId, RefreshAttempt replay, string latestLegitimateCookie)
    {
        replay.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        ErrorCode(replay.Body).Should().Be("REFRESH_TOKEN_REUSED");
        replay.Cookie.Should().BeNull();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
            stored.SessionVersion.Should().Be(1);
            stored.SessionsRevokedAt.Should().NotBeNull();
            (await db.AuditLogs.AsNoTracking().CountAsync(a => a.UserId == userId && a.Action == "REFRESH_TOKEN_REUSE"))
                .Should().Be(1);
        }

        var legitimateAfterRevocation = await RefreshAsync(latestLegitimateCookie, BrowserIp);
        legitimateAfterRevocation.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        ErrorCode(legitimateAfterRevocation.Body).Should().Be("SESSION_REVOKED");
    }

    private async Task<string> LoginAsync(User user)
    {
        using var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, AuthTestUsers.Password));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return TryReadRefreshCookie(response)!;
    }

    private async Task<RefreshAttempt> RefreshAsync(string cookie, string clientIp, string userAgent = BrowserAgent)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        request.Headers.Add("Cookie", cookie);
        request.Headers.Add(ApiWebApplicationFactory.TestClientIpHeader, clientIp);
        request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        var accessToken = response.StatusCode == HttpStatusCode.OK
            ? JsonDocument.Parse(body).RootElement.GetProperty("accessToken").GetString()
            : null;
        return new RefreshAttempt(response.StatusCode, body, TryReadRefreshCookie(response), accessToken);
    }

    private static string Jti(string cookie) =>
        new JwtSecurityTokenHandler().ReadJwtToken(cookie["refreshToken=".Length..]).Id;

    private static string? TryReadRefreshCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies.FirstOrDefault(c => c.StartsWith("refreshToken=", StringComparison.Ordinal) && !c.StartsWith("refreshToken=;", StringComparison.Ordinal))?.Split(';')[0]
            : null;

    private static string? ErrorCode(string body) =>
        JsonDocument.Parse(body).RootElement.GetProperty("errorCode").GetString();

    private static Task<HttpResponseMessage> GetWithBearerAsync(HttpClient client, string url, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    private sealed record RefreshAttempt(HttpStatusCode StatusCode, string Body, string? Cookie, string? AccessToken);
}
