using System.Text.RegularExpressions;
using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class DeploymentHardeningTests
{
    private static readonly string RepositoryRoot = LocateRepositoryRoot();

    [Theory]
    [InlineData("${POSTGRES_HOST_PORT:-5432}:5432")]
    [InlineData("9000:9000")]
    [InlineData("9001:9001")]
    [InlineData("5000:8080")]
    public void Compose_Should_Publish_Internal_Ports_On_Loopback_Only(string mapping)
    {
        var compose = Read("docker-compose.yml");

        compose.Should().Contain($"\"${{INTERNAL_BIND_ADDRESS:-127.0.0.1}}:{mapping}\"");
        PortLines(compose).Where(l => l.EndsWith(mapping + "\"", StringComparison.Ordinal))
            .Should().OnlyContain(l => l.Contains("INTERNAL_BIND_ADDRESS:-127.0.0.1"));
    }

    [Fact]
    public void Compose_Should_Publish_Only_The_Frontend_Publicly()
    {
        var publicLines = PortLines(Read("docker-compose.yml"))
            .Where(l => !l.Contains("INTERNAL_BIND_ADDRESS:-127.0.0.1"))
            .ToList();

        publicLines.Should().ContainSingle()
            .Which.Should().Be("- \"${FRONTEND_BIND_ADDRESS:-0.0.0.0}:${FRONTEND_HOST_PORT:-3000}:80\"");
    }

    [Fact]
    public void Compose_Images_Should_Be_Pinned_And_Never_Use_Latest()
    {
        var images = Regex.Matches(Read("docker-compose.yml"), @"^\s*image:\s*(\S+)\s*$", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value)
            .ToList();

        images.Should().NotBeEmpty();
        images.Should().OnlyContain(i => !i.EndsWith(":latest", StringComparison.Ordinal));
        images.Should().Contain(i => i.StartsWith("cgr.dev/chainguard/minio@sha256:", StringComparison.Ordinal));
        images.Should().Contain(i => Regex.IsMatch(i, @"^postgres:16\.\d+@sha256:[0-9a-f]{64}$"));
    }

    [Fact]
    public void Compose_Should_Pass_Auth_Cookie_Secure_Defaulting_To_True()
    {
        Read("docker-compose.yml").Should().Contain("AUTH_COOKIE_SECURE: ${AUTH_COOKIE_SECURE:-true}");
    }

    [Fact]
    public void Backend_Runtime_Image_Should_Run_As_A_Non_Root_User()
    {
        var dockerfile = Read(Path.Combine("backend", "Dockerfile"));
        var runtimeStage = dockerfile[dockerfile.LastIndexOf("FROM ", StringComparison.Ordinal)..];

        runtimeStage.Should().Contain("USER $APP_UID");
        runtimeStage.IndexOf("USER $APP_UID", StringComparison.Ordinal)
            .Should().BeLessThan(runtimeStage.IndexOf("ENTRYPOINT", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("add_header X-Frame-Options \"DENY\" always;")]
    [InlineData("add_header X-Content-Type-Options \"nosniff\" always;")]
    [InlineData("add_header Referrer-Policy \"strict-origin-when-cross-origin\" always;")]
    [InlineData("server_tokens off;")]
    public void Nginx_Should_Send_Basic_Security_Headers(string directive)
    {
        Read(Path.Combine("frontend", "nginx.conf")).Should().Contain(directive);
    }

    [Theory]
    [InlineData("default-src 'self'")]
    [InlineData("script-src 'self';")]
    [InlineData("style-src 'self' 'unsafe-inline'")]
    [InlineData("frame-src 'self' blob:")]
    [InlineData("object-src 'self' blob:")]
    [InlineData("frame-ancestors 'none'")]
    public void Nginx_Content_Security_Policy_Should_Fit_React_AntD_And_Blob_Pdf_Preview(string directive)
    {
        var csp = Regex.Match(Read(Path.Combine("frontend", "nginx.conf")), "add_header Content-Security-Policy \"([^\"]+)\" always;");

        csp.Success.Should().BeTrue();
        csp.Groups[1].Value.Should().Contain(directive);
        csp.Groups[1].Value.Should().NotContain("unsafe-eval");
    }

    [Fact]
    public void Nginx_Locations_Should_Not_Override_The_Server_Level_Headers()
    {
        var config = Read(Path.Combine("frontend", "nginx.conf"));
        var locations = Regex.Matches(config, @"location\s+[^{]+\{[^}]*\}", RegexOptions.Singleline);

        locations.Should().NotBeEmpty();
        locations.Should().OnlyContain(m => !m.Value.Contains("add_header"));
    }

    private static IEnumerable<string> PortLines(string compose) =>
        compose.Split('\n')
            .Select(l => l.Trim())
            .Where(l => Regex.IsMatch(l, @"^- ""[^""]*:\d+""$"));

    private static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(RepositoryRoot, relativePath)).Replace("\r\n", "\n");

    private static string LocateRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root with docker-compose.yml was not found.");
    }
}
