using System.Net;
using EInvoiceAudit.Api.Extensions;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public class ForwardedHeadersTrustTests
{
    private const string SpoofedClientIp = "10.1.7.9";

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("  ", " ; ")]
    public void Empty_Trusted_Proxy_Settings_Should_Trust_No_Proxy_Including_Loopback(string? proxies, string? networks)
    {
        var options = BuildOptions(proxies, networks);

        options.KnownProxies.Should().BeEmpty();
        options.KnownNetworks.Should().BeEmpty();
        options.ForwardedHeaders.Should().Be(ForwardedHeaders.None);
    }

    [Fact]
    public void Configured_Trusted_Proxy_Should_Replace_The_Default_Loopback_Entries()
    {
        var options = BuildOptions("172.28.0.10", null);

        options.KnownProxies.Should().Equal(IPAddress.Parse("172.28.0.10"));
        options.KnownNetworks.Should().BeEmpty();
        options.ForwardedHeaders.Should().Be(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("172.28.0.1")]
    public async Task Empty_Trusted_Proxies_Should_Ignore_Spoofed_X_Forwarded_For(string connectionIp)
    {
        var context = await RunForwardedHeadersAsync(BuildOptions(null, null), connectionIp, SpoofedClientIp);

        context.Connection.RemoteIpAddress.Should().Be(IPAddress.Parse(connectionIp));
        context.Request.Headers["X-Forwarded-For"].ToString().Should().Be(SpoofedClientIp);
    }

    [Fact]
    public async Task Explicit_Loopback_Proxy_Should_Apply_X_Forwarded_For()
    {
        var context = await RunForwardedHeadersAsync(BuildOptions("127.0.0.1", null), "127.0.0.1", "203.0.113.25");

        context.Connection.RemoteIpAddress.Should().Be(IPAddress.Parse("203.0.113.25"));
    }

    [Fact]
    public async Task Compose_Edge_Proxy_Should_Apply_X_Forwarded_For_Only_From_The_Nginx_Address()
    {
        var options = BuildOptions("172.28.0.10", null);

        var fromNginx = await RunForwardedHeadersAsync(options, "172.28.0.10", "203.0.113.25");
        var fromGateway = await RunForwardedHeadersAsync(options, "172.28.0.1", SpoofedClientIp);
        var fromLoopback = await RunForwardedHeadersAsync(options, "127.0.0.1", SpoofedClientIp);

        fromNginx.Connection.RemoteIpAddress.Should().Be(IPAddress.Parse("203.0.113.25"));
        fromGateway.Connection.RemoteIpAddress.Should().Be(IPAddress.Parse("172.28.0.1"));
        fromLoopback.Connection.RemoteIpAddress.Should().Be(IPAddress.Loopback);
    }

    [Fact]
    public async Task Trusted_Proxy_Network_Should_Apply_X_Forwarded_For_Inside_The_Cidr_Only()
    {
        var options = BuildOptions(null, "172.28.0.0/24");

        var inside = await RunForwardedHeadersAsync(options, "172.28.0.10", "203.0.113.25");
        var outside = await RunForwardedHeadersAsync(options, "172.29.0.10", SpoofedClientIp);
        var loopback = await RunForwardedHeadersAsync(options, "127.0.0.1", SpoofedClientIp);

        inside.Connection.RemoteIpAddress.Should().Be(IPAddress.Parse("203.0.113.25"));
        outside.Connection.RemoteIpAddress.Should().Be(IPAddress.Parse("172.29.0.10"));
        loopback.Connection.RemoteIpAddress.Should().Be(IPAddress.Loopback);
    }

    [Fact]
    public async Task Trusted_Proxy_Should_Use_Only_The_Last_Hop_So_Client_Supplied_Prefixes_Are_Ignored()
    {
        var context = await RunForwardedHeadersAsync(
            BuildOptions("127.0.0.1", null),
            "127.0.0.1",
            $"{SpoofedClientIp}, 203.0.113.25");

        context.Connection.RemoteIpAddress.Should().Be(IPAddress.Parse("203.0.113.25"));
    }

    [Theory]
    [InlineData("TRUSTED_PROXIES", "not-an-ip")]
    [InlineData("TRUSTED_PROXY_NETWORKS", "172.28.0.0/33")]
    [InlineData("TRUSTED_PROXY_NETWORKS", "172.28.0.0")]
    public void Invalid_Trusted_Proxy_Settings_Should_Fail_Fast(string key, string value)
    {
        var act = () => BuildOptions(
            key == "TRUSTED_PROXIES" ? value : null,
            key == "TRUSTED_PROXY_NETWORKS" ? value : null);

        act.Should().Throw<InvalidOperationException>().WithMessage($"{key} contains an invalid*");
    }

    private static ForwardedHeadersOptions BuildOptions(string? proxies, string? networks)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TRUSTED_PROXIES"] = proxies,
                ["TRUSTED_PROXY_NETWORKS"] = networks
            })
            .Build();

        var services = new ServiceCollection();
        services.AddAuthProtection(configuration);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
    }

    private static async Task<HttpContext> RunForwardedHeadersAsync(
        ForwardedHeadersOptions options,
        string connectionIp,
        string forwardedFor)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(connectionIp);
        context.Request.Headers["X-Forwarded-For"] = forwardedFor;

        var middleware = new ForwardedHeadersMiddleware(
            _ => Task.CompletedTask,
            NullLoggerFactory.Instance,
            Options.Create(options));
        await middleware.Invoke(context);
        return context;
    }
}
