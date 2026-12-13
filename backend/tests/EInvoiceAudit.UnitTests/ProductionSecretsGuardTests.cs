using EInvoiceAudit.Api.Services;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public class ProductionSecretsGuardTests
{
    private const string StrongJwtSecret = "q7N3xV9pL2mR8tY4wZ6bC1dF5gH0jK3sA9eU7iO2nM4vB8cX";
    private const string StrongSeedPassword = "Adm1n!Seed#2026-Rotated";
    private const string StrongPostgresPassword = "pg-9Xr!T4uV7wQ2zL8m";
    private const string StrongMinioSecret = "minio-6Hs!K3pW9yE1tN5c";

    [Theory]
    [InlineData("Production", true)]
    [InlineData("Staging", true)]
    [InlineData("production", true)]
    [InlineData("Development", false)]
    [InlineData("Testing", false)]
    public void IsProductionLike_Should_Exclude_Only_Development_And_Testing(string environment, bool expected)
    {
        ProductionSecretsGuard.IsProductionLike(environment).Should().Be(expected);
    }

    [Theory]
    [InlineData("change_me_min_32_chars_secret_key")]
    [InlineData("ChangeMe@123")]
    [InlineData("change_me_strong_password")]
    [InlineData("change_me_minio_secret")]
    [InlineData("CHANGE-ME-please-0123456789abcdef")]
    [InlineData("minioadmin")]
    [InlineData("password")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void IsPlaceholder_Should_Flag_Published_Defaults_And_Blank_Values(string? value)
    {
        ProductionSecretsGuard.IsPlaceholder(value).Should().BeTrue();
    }

    [Fact]
    public void Strong_Secrets_Should_Produce_No_Findings()
    {
        ProductionSecretsGuard.FindInsecureSecrets(StrongConfiguration()).Should().BeEmpty();
        ProductionSecretsGuard.IsPlaceholder(StrongJwtSecret).Should().BeFalse();
    }

    [Fact]
    public void Production_With_The_Default_Jwt_Secret_Should_Fail_Fast_Without_Leaking_The_Value()
    {
        var configuration = StrongConfiguration(("JWT_SECRET", "change_me_min_32_chars_secret_key"));

        var act = () => ProductionSecretsGuard.EnsureSafeForEnvironment(configuration, "Production");

        var error = act.Should().Throw<InsecureProductionConfigurationException>().Which;
        error.Message.Should().Contain("JWT_SECRET").And.Contain("Production").And.Contain("openssl rand -base64 48");
        error.Message.Should().NotContain("change_me_min_32_chars_secret_key");
        error.Findings.Should().ContainSingle();
    }

    [Fact]
    public void Production_With_A_Short_Jwt_Secret_Should_Fail_Fast()
    {
        var configuration = StrongConfiguration(("JWT_SECRET", "S3cure-but-short!"));

        var act = () => ProductionSecretsGuard.EnsureSafeForEnvironment(configuration, "Production");

        act.Should().Throw<InsecureProductionConfigurationException>()
            .Which.Findings.Should().ContainSingle(f => f.Contains("32 bytes"));
    }

    [Fact]
    public void Production_With_The_Default_Seed_Admin_Password_Should_Fail_Fast()
    {
        var configuration = StrongConfiguration(("SEED_ADMIN_PASSWORD", "ChangeMe@123"));

        var act = () => ProductionSecretsGuard.EnsureSafeForEnvironment(configuration, "Production");

        act.Should().Throw<InsecureProductionConfigurationException>()
            .Which.Findings.Should().ContainSingle(f => f.StartsWith("SEED_ADMIN_PASSWORD"));
    }

    [Fact]
    public void Production_With_Default_Database_And_Object_Storage_Secrets_Should_Fail_Fast()
    {
        var configuration = StrongConfiguration(
            ("POSTGRES_PASSWORD", "change_me_strong_password"),
            ("MINIO_SECRET_KEY", "change_me_minio_secret"));

        var act = () => ProductionSecretsGuard.EnsureSafeForEnvironment(configuration, "Production");

        act.Should().Throw<InsecureProductionConfigurationException>()
            .Which.Findings.Should().HaveCount(2)
            .And.Contain(f => f.StartsWith("POSTGRES_PASSWORD"))
            .And.Contain(f => f.StartsWith("MINIO_SECRET_KEY"));
    }

    [Fact]
    public void Production_Should_Check_The_Effective_Connection_String_Password_And_Code_Fallbacks()
    {
        var configuration = Build(
            ("JWT_SECRET", StrongJwtSecret),
            ("ConnectionStrings:DefaultConnection", "Host=db;Database=einvoice;Username=app;Password=change_me_strong_password"));

        var findings = ProductionSecretsGuard.FindInsecureSecrets(configuration);

        findings.Should().Contain(f => f.StartsWith("POSTGRES_PASSWORD"));
        findings.Should().Contain(f => f.StartsWith("MINIO_SECRET_KEY"));
        findings.Should().NotContain(f => f.StartsWith("SEED_ADMIN_PASSWORD"));
    }

    [Fact]
    public void Production_With_Strong_Secrets_Should_Start()
    {
        var act = () => ProductionSecretsGuard.EnsureSafeForEnvironment(StrongConfiguration(), "Production");

        act.Should().NotThrow().Which.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void Development_And_Testing_Should_Allow_Default_Secrets_And_Return_Them_As_Warnings(string environment)
    {
        var configuration = Build(
            ("JWT_SECRET", "change_me_min_32_chars_secret_key"),
            ("SEED_ADMIN_PASSWORD", "ChangeMe@123"),
            ("POSTGRES_PASSWORD", "change_me_strong_password"),
            ("MINIO_SECRET_KEY", "change_me_minio_secret"));

        var findings = ProductionSecretsGuard.EnsureSafeForEnvironment(configuration, environment);

        findings.Should().HaveCount(4);
    }

    [Fact]
    public async Task Startup_Guard_Should_Fail_The_Host_Start_In_Production_With_Default_Secrets()
    {
        var guard = new ProductionSecretsStartupGuard(
            StrongConfiguration(("JWT_SECRET", "change_me_min_32_chars_secret_key")),
            new FixedHostEnvironment("Production"),
            NullLogger<ProductionSecretsStartupGuard>.Instance);

        var act = () => guard.StartAsync(CancellationToken.None);

        await act.Should().ThrowAsync<InsecureProductionConfigurationException>();
    }

    [Fact]
    public async Task Startup_Guard_Should_Let_Development_Start_With_Default_Secrets()
    {
        var guard = new ProductionSecretsStartupGuard(
            Build(("JWT_SECRET", "change_me_min_32_chars_secret_key")),
            new FixedHostEnvironment("Development"),
            NullLogger<ProductionSecretsStartupGuard>.Instance);

        var act = () => guard.StartAsync(CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("ChangeMe@123")]
    public async Task Seeder_Should_Refuse_To_Create_The_First_Admin_In_Production_Without_A_Strong_Password(string? seedPassword)
    {
        await using var db = CreateContext();
        var seeder = CreateSeeder(db, enforce: true, ("SEED_ADMIN_PASSWORD", seedPassword));

        var act = () => seeder.SeedAsync();

        await act.Should().ThrowAsync<InsecureProductionConfigurationException>()
            .WithMessage("*SEED_ADMIN_PASSWORD*");
        (await db.Users.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Seeder_Should_Create_The_First_Admin_In_Production_With_A_Strong_Password()
    {
        await using var db = CreateContext();
        var seeder = CreateSeeder(db, enforce: true, ("SEED_ADMIN_PASSWORD", StrongSeedPassword));

        await seeder.SeedAsync();

        var admin = await db.Users.SingleAsync();
        admin.Role.Should().Be(UserRole.ADMIN);
        new PasswordHasher().Verify(StrongSeedPassword, admin.PasswordHash).Should().BeTrue();
    }

    [Fact]
    public async Task Seeder_Should_Not_Require_A_Seed_Password_In_Production_When_The_Admin_Already_Exists()
    {
        await using var db = CreateContext();
        await CreateSeeder(db, enforce: true, ("SEED_ADMIN_PASSWORD", StrongSeedPassword)).SeedAsync();
        var seeder = CreateSeeder(db, enforce: true, ("SEED_ADMIN_PASSWORD", null));

        var act = () => seeder.SeedAsync();

        await act.Should().NotThrowAsync();
        (await db.Users.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Seeder_Should_Keep_The_Development_Default_Admin_Password()
    {
        await using var db = CreateContext();
        var seeder = CreateSeeder(db, enforce: false, ("SEED_ADMIN_PASSWORD", null));

        await seeder.SeedAsync();

        var admin = await db.Users.SingleAsync();
        new PasswordHasher().Verify(DbSeeder.DevelopmentSeedAdminPassword, admin.PasswordHash).Should().BeTrue();
    }

    private static IConfiguration StrongConfiguration(params (string Key, string? Value)[] overrides)
    {
        var values = new Dictionary<string, string?>
        {
            ["JWT_SECRET"] = StrongJwtSecret,
            ["SEED_ADMIN_PASSWORD"] = StrongSeedPassword,
            ["POSTGRES_PASSWORD"] = StrongPostgresPassword,
            ["MINIO_SECRET_KEY"] = StrongMinioSecret
        };
        foreach (var (key, value) in overrides)
        {
            values[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static IConfiguration Build(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => v.Value))
            .Build();

    private static AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static DbSeeder CreateSeeder(AppDbContext db, bool enforce, params (string Key, string? Value)[] configuration) =>
        new(
            db,
            new PasswordHasher(),
            Build(configuration.Append(("SEED_ADMIN_EMAIL", "admin@prod.test")).ToArray()),
            NullLogger<DbSeeder>.Instance,
            Options.Create(new SecretsEnforcementOptions
            {
                EnforceProductionSecrets = enforce,
                EnvironmentName = enforce ? "Production" : "Development"
            }));

    private sealed class FixedHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "EInvoiceAudit.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
