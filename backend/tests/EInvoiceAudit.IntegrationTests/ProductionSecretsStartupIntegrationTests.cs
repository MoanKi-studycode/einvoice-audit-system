using System.Net;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;

namespace EInvoiceAudit.IntegrationTests;

public class ProductionSecretsStartupIntegrationTests
{
    [IntegrationFact]
    public void Production_Host_Should_Refuse_To_Start_With_The_Shipped_Default_Secrets()
    {
        using var factory = new ProductionApiFactory(new Dictionary<string, string?>());

        var act = () => factory.CreateClient();

        var error = act.Should().Throw<Exception>().Which;
        var insecure = Unwrap(error).Should().BeOfType<InsecureProductionConfigurationException>().Subject;
        insecure.Findings.Should().Contain(f => f.StartsWith("JWT_SECRET"))
            .And.Contain(f => f.StartsWith("SEED_ADMIN_PASSWORD"))
            .And.Contain(f => f.StartsWith("POSTGRES_PASSWORD"))
            .And.Contain(f => f.StartsWith("MINIO_SECRET_KEY"));
    }

    [IntegrationFact]
    public void Production_Host_Should_Refuse_To_Start_When_Only_The_Jwt_Secret_Is_Still_The_Default()
    {
        using var factory = new ProductionApiFactory(StrongSecrets(("JWT_SECRET", "change_me_min_32_chars_secret_key")));

        var act = () => factory.CreateClient();

        var insecure = Unwrap(act.Should().Throw<Exception>().Which)
            .Should().BeOfType<InsecureProductionConfigurationException>().Subject;
        insecure.Findings.Should().ContainSingle().Which.Should().StartWith("JWT_SECRET");
    }

    [IntegrationFact]
    public void Production_Host_Should_Refuse_To_Start_When_Only_The_Seed_Admin_Password_Is_Still_The_Default()
    {
        using var factory = new ProductionApiFactory(StrongSecrets(("SEED_ADMIN_PASSWORD", "ChangeMe@123")));

        var act = () => factory.CreateClient();

        var insecure = Unwrap(act.Should().Throw<Exception>().Which)
            .Should().BeOfType<InsecureProductionConfigurationException>().Subject;
        insecure.Findings.Should().ContainSingle().Which.Should().StartWith("SEED_ADMIN_PASSWORD");
    }

    [IntegrationFact]
    public async Task Production_Host_Should_Start_With_Strong_Secrets()
    {
        using var factory = new ProductionApiFactory(StrongSecrets());
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [IntegrationFact]
    public async Task Development_Host_Should_Still_Start_With_The_Shipped_Default_Secrets()
    {
        using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static Exception Unwrap(Exception error)
    {
        var current = error;
        while (current is not InsecureProductionConfigurationException && current.InnerException is not null)
        {
            current = current.InnerException;
        }

        return current is AggregateException aggregate && aggregate.InnerExceptions.Count == 1
            ? Unwrap(aggregate.InnerExceptions[0])
            : current;
    }

    private static Dictionary<string, string?> StrongSecrets(params (string Key, string? Value)[] overrides)
    {
        var values = new Dictionary<string, string?>
        {
            ["JWT_SECRET"] = "q7N3xV9pL2mR8tY4wZ6bC1dF5gH0jK3sA9eU7iO2nM4vB8cX",
            ["SEED_ADMIN_PASSWORD"] = "Adm1n!Seed#2026-Rotated",
            ["POSTGRES_PASSWORD"] = "pg-9Xr!T4uV7wQ2zL8m",
            ["MINIO_SECRET_KEY"] = "minio-6Hs!K3pW9yE1tN5c"
        };
        foreach (var (key, value) in overrides)
        {
            values[key] = value;
        }

        return values;
    }

    private sealed class ProductionApiFactory(IReadOnlyDictionary<string, string?> secrets) : ApiWebApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseEnvironment("Production");
        }

        protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration()
        {
            var values = new Dictionary<string, string?>(secrets)
            {
                ["SKIP_STARTUP_INIT"] = "true"
            };
            return values;
        }
    }
}
