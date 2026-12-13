using System.Net;
using System.Net.Http.Json;
using EInvoiceAudit.Application.DTOs;
using FluentAssertions;

namespace EInvoiceAudit.IntegrationTests;

public sealed class InsecureCookieApiFactory : ApiWebApplicationFactory
{
    protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration() =>
        new Dictionary<string, string?> { ["AUTH_COOKIE_SECURE"] = "false" };
}

public class AuthCookieSecureIntegrationTests :
    IClassFixture<ApiWebApplicationFactory>,
    IClassFixture<InsecureCookieApiFactory>
{
    private const string SellerTaxCode = "0105555555";
    private const string SellerName = "CÔNG TY TNHH COOKIE";

    private readonly ApiWebApplicationFactory _secureFactory;
    private readonly InsecureCookieApiFactory _insecureFactory;

    public AuthCookieSecureIntegrationTests(ApiWebApplicationFactory secureFactory, InsecureCookieApiFactory insecureFactory)
    {
        _secureFactory = secureFactory;
        _insecureFactory = insecureFactory;
    }

    [IntegrationFact]
    public async Task By_Default_The_Refresh_Cookie_Should_Be_Secure_On_Login_Refresh_And_Logout()
    {
        var cookies = await RunSessionAsync(_secureFactory);

        cookies.Should().HaveCount(3).And.OnlyContain(c => HasAttribute(c, "secure"));
        cookies.Should().OnlyContain(c => HasAttribute(c, "httponly") && HasAttribute(c, "samesite=strict"));
    }

    [IntegrationFact]
    public async Task With_Auth_Cookie_Secure_False_The_Refresh_Cookie_Should_Drop_Only_The_Secure_Flag()
    {
        var cookies = await RunSessionAsync(_insecureFactory);

        cookies.Should().HaveCount(3).And.OnlyContain(c => !HasAttribute(c, "secure"));
        cookies.Should().OnlyContain(c => HasAttribute(c, "httponly") && HasAttribute(c, "samesite=strict"));
    }

    private static async Task<List<string>> RunSessionAsync(ApiWebApplicationFactory factory)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(factory, "Cookie", (SellerTaxCode, SellerName));
        using var client = factory.CreateClient();
        var cookies = new List<string>();

        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(tenant.Email, UploadTestTenant.Password));
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var loginCookie = RefreshCookie(login);
        cookies.Add(loginCookie);

        using var refreshRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        refreshRequest.Headers.Add("Cookie", loginCookie.Split(';')[0]);
        using var refresh = await client.SendAsync(refreshRequest);
        refresh.StatusCode.Should().Be(HttpStatusCode.OK);
        var refreshCookie = RefreshCookie(refresh);
        cookies.Add(refreshCookie);

        using var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        logoutRequest.Headers.Add("Cookie", refreshCookie.Split(';')[0]);
        using var logout = await client.SendAsync(logoutRequest);
        logout.StatusCode.Should().Be(HttpStatusCode.NoContent);
        cookies.Add(RefreshCookie(logout));

        return cookies;
    }

    private static string RefreshCookie(HttpResponseMessage response)
    {
        response.Headers.TryGetValues("Set-Cookie", out var values).Should().BeTrue();
        return values!.Single(v => v.StartsWith("refreshToken=", StringComparison.Ordinal));
    }

    private static bool HasAttribute(string setCookie, string attribute) =>
        setCookie.Split(';').Skip(1).Any(a => string.Equals(a.Trim(), attribute, StringComparison.OrdinalIgnoreCase));
}
