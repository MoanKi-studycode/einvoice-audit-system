using System.Net;
using System.Net.Http.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public sealed class EmptyTrustedProxiesIntegrationTests : IClassFixture<EmptyTrustedProxiesIntegrationTests.NoTrustedProxyFactory>
{
    private readonly NoTrustedProxyFactory _factory;

    public EmptyTrustedProxiesIntegrationTests(NoTrustedProxyFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Spoofed_X_Forwarded_For_From_Loopback_Should_Not_Bypass_The_Login_Rate_Limit()
    {
        var attempts = TrustedProxyScenario.CreateAttempts(TrustedProxyScenario.LoginLimit + 1);
        try
        {
            using var client = _factory.CreateClient();
            var statuses = new List<HttpStatusCode>();
            foreach (var attempt in attempts)
            {
                using var response = await TrustedProxyScenario.LoginAsync(client, attempt.Email, attempt.ForwardedFor);
                statuses.Add(response.StatusCode);
            }

            statuses.Take(TrustedProxyScenario.LoginLimit).Should().OnlyContain(s => s == HttpStatusCode.Unauthorized);
            statuses.Last().Should().Be(HttpStatusCode.TooManyRequests);

            var recordedIps = await TrustedProxyScenario.RecordedIpsAsync(_factory, attempts[0].Email, "127.0.0.1", attempts[0].ForwardedFor);
            recordedIps.Should().Equal("127.0.0.1");
        }
        finally
        {
            await TrustedProxyScenario.ResetAsync(_factory, attempts);
        }
    }

    public sealed class NoTrustedProxyFactory : ApiWebApplicationFactory
    {
        protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration() =>
            TrustedProxyScenario.Configuration(trustedProxies: string.Empty);
    }
}

public sealed class LoopbackTrustedProxyIntegrationTests : IClassFixture<LoopbackTrustedProxyIntegrationTests.LoopbackTrustedProxyFactory>
{
    private readonly LoopbackTrustedProxyFactory _factory;

    public LoopbackTrustedProxyIntegrationTests(LoopbackTrustedProxyFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Explicitly_Trusted_Loopback_Proxy_Should_Use_The_Forwarded_Client_Ip()
    {
        var distinctClients = TrustedProxyScenario.CreateAttempts(TrustedProxyScenario.LoginLimit + 1);
        var sameClient = TrustedProxyScenario.CreateAttempts(TrustedProxyScenario.LoginLimit + 1)
            .Select(a => a with { ForwardedFor = "203.0.113.77" })
            .ToArray();
        try
        {
            using var client = _factory.CreateClient();
            foreach (var attempt in distinctClients)
            {
                using var response = await TrustedProxyScenario.LoginAsync(client, attempt.Email, attempt.ForwardedFor);
                response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            }

            var recordedIps = await TrustedProxyScenario.RecordedIpsAsync(
                _factory,
                distinctClients[0].Email,
                "127.0.0.1",
                distinctClients[0].ForwardedFor);
            recordedIps.Should().Equal(distinctClients[0].ForwardedFor);

            var statuses = new List<HttpStatusCode>();
            foreach (var attempt in sameClient)
            {
                using var response = await TrustedProxyScenario.LoginAsync(client, attempt.Email, attempt.ForwardedFor);
                statuses.Add(response.StatusCode);
            }

            statuses.Take(TrustedProxyScenario.LoginLimit).Should().OnlyContain(s => s == HttpStatusCode.Unauthorized);
            statuses.Last().Should().Be(HttpStatusCode.TooManyRequests);
        }
        finally
        {
            await TrustedProxyScenario.ResetAsync(_factory, distinctClients.Concat(sameClient).ToArray());
        }
    }

    public sealed class LoopbackTrustedProxyFactory : ApiWebApplicationFactory
    {
        protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration() =>
            TrustedProxyScenario.Configuration(trustedProxies: "127.0.0.1");
    }
}

internal static class TrustedProxyScenario
{
    public const int LoginLimit = 3;

    public sealed record Attempt(string Email, string ForwardedFor);

    public static IReadOnlyDictionary<string, string?> Configuration(string trustedProxies) =>
        new Dictionary<string, string?>
        {
            ["TRUSTED_PROXIES"] = trustedProxies,
            ["TRUSTED_PROXY_NETWORKS"] = string.Empty,
            ["AUTH_LOGIN_RATE_LIMIT_PER_MINUTE"] = LoginLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

    public static Attempt[] CreateAttempts(int count) =>
        Enumerable.Range(1, count)
            .Select(i => new Attempt($"xff-{Guid.NewGuid():N}@local.test", $"10.1.{i}.9"))
            .ToArray();

    public static Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(email, "Wrong@123"))
        };
        request.Headers.Add(ApiWebApplicationFactory.TestClientIpHeader, "127.0.0.1");
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return client.SendAsync(request);
    }

    public static async Task<IReadOnlyList<string>> RecordedIpsAsync(
        ApiWebApplicationFactory factory,
        string email,
        params string[] candidateIps)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var keys = candidateIps.ToDictionary(ip => PostgresLoginThrottleService.AccountIpKey(email, ip), ip => ip);
        var stored = await db.LoginThrottles.AsNoTracking()
            .Where(x => keys.Keys.Contains(x.ThrottleKey))
            .Select(x => x.ThrottleKey)
            .ToListAsync();
        return stored.Select(key => keys[key]).ToList();
    }

    public static async Task ResetAsync(ApiWebApplicationFactory factory, IReadOnlyCollection<Attempt> attempts)
    {
        using var scope = factory.Services.CreateScope();
        var throttle = scope.ServiceProvider.GetRequiredService<ILoginThrottleService>();
        foreach (var attempt in attempts)
        {
            await throttle.ResetAsync(attempt.Email, "127.0.0.1");
            await throttle.ResetAsync(attempt.Email, attempt.ForwardedFor);
        }
    }
}
