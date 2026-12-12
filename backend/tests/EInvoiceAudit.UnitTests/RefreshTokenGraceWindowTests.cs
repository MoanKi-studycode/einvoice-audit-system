using System.IdentityModel.Tokens.Jwt;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public sealed class RefreshTokenGraceWindowTests
{
    private const string BrowserAgent = "Mozilla/5.0 (Windows NT 10.0) Chrome/131";

    private static readonly RefreshRequestContext Browser = new("203.0.113.10", BrowserAgent);

    private readonly string _databaseName = $"refresh-grace-{Guid.NewGuid():N}";
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.Zero));
    private readonly Guid _userId = Guid.NewGuid();

    [Fact]
    public async Task Retry_From_The_Same_Browser_Within_The_Window_Should_Return_The_Unused_Successor()
    {
        await using var db = CreateContext();
        var (consumed, successor) = await SeedRotationAsync(db, Browser, consumedSecondsAgo: 2);

        var rotation = await CreateService(db).FindGraceRotationAsync(consumed, Browser);

        rotation.Should().Be(successor);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(120)]
    public async Task Retry_After_The_Window_Should_Not_Be_Forgiven(int consumedSecondsAgo)
    {
        await using var db = CreateContext();
        var (consumed, _) = await SeedRotationAsync(db, Browser, consumedSecondsAgo);

        (await CreateService(db).FindGraceRotationAsync(consumed, Browser)).Should().BeNull();
    }

    [Theory]
    [InlineData("198.51.100.7", BrowserAgent)]
    [InlineData("203.0.113.10", "curl/8.5")]
    [InlineData(null, BrowserAgent)]
    [InlineData("   ", BrowserAgent)]
    public async Task Retry_From_Another_Or_Unknown_Context_Should_Not_Be_Forgiven(string? ipAddress, string userAgent)
    {
        await using var db = CreateContext();
        var (consumed, _) = await SeedRotationAsync(db, Browser, consumedSecondsAgo: 1);

        (await CreateService(db).FindGraceRotationAsync(consumed, new RefreshRequestContext(ipAddress, userAgent)))
            .Should().BeNull();
    }

    [Fact]
    public async Task Older_Generation_Token_Should_Not_Be_Forgiven_Once_Its_Successor_Was_Used()
    {
        await using var db = CreateContext();
        var (consumed, successor) = await SeedRotationAsync(db, Browser, consumedSecondsAgo: 2);
        db.RevokedRefreshTokens.Add(new RevokedRefreshToken
        {
            Jti = successor.Jti,
            UserId = _userId,
            ExpiresAt = successor.ExpiresAtUtc,
            RevokedAt = _clock.GetUtcNow().AddSeconds(-1),
            ReplacedByJti = Guid.NewGuid().ToString("N"),
            ReplacementIssuedAt = _clock.GetUtcNow().AddSeconds(-1),
            ReplacementExpiresAt = _clock.GetUtcNow().AddDays(7),
            ConsumerFingerprint = UserSessionService.Fingerprint(Browser)
        });
        await db.SaveChangesAsync();

        (await CreateService(db).FindGraceRotationAsync(consumed, Browser)).Should().BeNull();
    }

    [Fact]
    public async Task Token_Revoked_By_Logout_Should_Never_Be_Forgiven()
    {
        await using var db = CreateContext();
        var claims = new RefreshTokenClaims(_userId, Guid.NewGuid(), Guid.NewGuid().ToString("N"), _clock.GetUtcNow().AddDays(7), 0);
        db.RevokedRefreshTokens.Add(new RevokedRefreshToken
        {
            Jti = claims.Jti,
            UserId = _userId,
            ExpiresAt = claims.ExpiresAtUtc,
            RevokedAt = _clock.GetUtcNow().AddSeconds(-1)
        });
        await db.SaveChangesAsync();

        (await CreateService(db).FindGraceRotationAsync(claims, Browser)).Should().BeNull();
    }

    [Fact]
    public async Task Token_Of_Another_User_Or_Never_Consumed_Should_Not_Be_Forgiven()
    {
        await using var db = CreateContext();
        var (consumed, _) = await SeedRotationAsync(db, Browser, consumedSecondsAgo: 1);
        var service = CreateService(db);

        (await service.FindGraceRotationAsync(consumed with { UserId = Guid.NewGuid() }, Browser)).Should().BeNull();
        (await service.FindGraceRotationAsync(consumed with { Jti = Guid.NewGuid().ToString("N") }, Browser)).Should().BeNull();
    }

    [Fact]
    public async Task Grace_Window_Of_Zero_Should_Disable_Forgiveness()
    {
        await using var db = CreateContext();
        var (consumed, _) = await SeedRotationAsync(db, Browser, consumedSecondsAgo: 0);

        (await CreateService(db, graceSeconds: 0).FindGraceRotationAsync(consumed, Browser)).Should().BeNull();
    }

    [Fact]
    public void Fingerprint_Should_Bind_Ip_And_User_Agent_Without_Storing_Them()
    {
        var fingerprint = UserSessionService.Fingerprint(Browser);

        fingerprint.Should().MatchRegex("^[0-9a-f]{64}$");
        fingerprint.Should().NotContain("203.0.113.10");
        UserSessionService.Fingerprint(Browser with { UserAgent = "other" }).Should().NotBe(fingerprint);
        UserSessionService.Fingerprint(Browser with { IpAddress = "203.0.113.11" }).Should().NotBe(fingerprint);
        UserSessionService.Fingerprint(Browser with { IpAddress = null }).Should().BeNull();
        UserSessionService.Fingerprint(null).Should().BeNull();
    }

    [Fact]
    public void Reissuing_A_Rotation_Should_Produce_The_Exact_Same_Refresh_Token()
    {
        var jwt = new JwtTokenService(
            Options.Create(new JwtOptions
            {
                Secret = "unit_test_secret_key_that_is_at_least_32_bytes_long!",
                Issuer = "EInvoiceAuditApi",
                Audience = "EInvoiceAuditWeb",
                AccessTokenMinutes = 30,
                RefreshTokenDays = 7
            }),
            CreateContext());
        var user = new User
        {
            Id = _userId,
            CompanyId = Guid.NewGuid(),
            Email = "f5@local.test",
            FullName = "F5",
            Role = UserRole.ACCOUNTANT,
            IsActive = true,
            SessionVersion = 4
        };
        var rotation = jwt.CreateRefreshRotation();

        var first = jwt.GenerateRefreshToken(user, rotation);
        var second = jwt.GenerateRefreshToken(user, rotation);

        second.Token.Should().Be(first.Token);
        first.Jti.Should().Be(rotation.Jti);
        first.ExpiresAtUtc.Should().Be(rotation.ExpiresAtUtc);
        rotation.IssuedAtUtc.Millisecond.Should().Be(0);
        rotation.ExpiresAtUtc.Should().Be(rotation.IssuedAtUtc.AddDays(7));
        var parsed = new JwtSecurityTokenHandler().ReadJwtToken(first.Token);
        parsed.Id.Should().Be(rotation.Jti);
        parsed.ValidTo.Should().Be(rotation.ExpiresAtUtc.UtcDateTime);
        jwt.CreateRefreshRotation().Jti.Should().NotBe(rotation.Jti);
    }

    [Theory]
    [InlineData(null, 5)]
    [InlineData("0", 0)]
    [InlineData("12", 12)]
    [InlineData("30", 30)]
    public void Grace_Window_Should_Be_Configurable_Within_Safe_Bounds(string? raw, int expected)
    {
        var options = new LoginProtectionOptions();
        LoginProtectionOptionsSetup.Bind(options, BuildConfiguration(raw));

        options.RefreshReuseGraceSeconds.Should().Be(expected);
    }

    [Theory]
    [InlineData("31")]
    [InlineData("-1")]
    [InlineData("five")]
    public void Grace_Window_Outside_Safe_Bounds_Should_Fail_Startup(string raw)
    {
        var act = () => LoginProtectionOptionsSetup.Bind(new LoginProtectionOptions(), BuildConfiguration(raw));

        act.Should().Throw<InvalidOperationException>().WithMessage("*AUTH_REFRESH_REUSE_GRACE_SECONDS*");
    }

    private static IConfiguration BuildConfiguration(string? graceSeconds) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AUTH_REFRESH_REUSE_GRACE_SECONDS"] = graceSeconds })
            .Build();

    private async Task<(RefreshTokenClaims Consumed, RefreshRotation Successor)> SeedRotationAsync(
        AppDbContext db,
        RefreshRequestContext consumer,
        int consumedSecondsAgo)
    {
        var now = _clock.GetUtcNow();
        var consumed = new RefreshTokenClaims(_userId, Guid.NewGuid(), Guid.NewGuid().ToString("N"), now.AddDays(6), 0);
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(now.AddSeconds(-consumedSecondsAgo).ToUnixTimeSeconds());
        var successor = new RefreshRotation(Guid.NewGuid().ToString("N"), issuedAt, issuedAt.AddDays(7));

        db.RevokedRefreshTokens.Add(new RevokedRefreshToken
        {
            Jti = consumed.Jti,
            UserId = _userId,
            ExpiresAt = consumed.ExpiresAtUtc,
            RevokedAt = now.AddSeconds(-consumedSecondsAgo),
            ReplacedByJti = successor.Jti,
            ReplacementIssuedAt = successor.IssuedAtUtc,
            ReplacementExpiresAt = successor.ExpiresAtUtc,
            ConsumerFingerprint = UserSessionService.Fingerprint(consumer)
        });
        await db.SaveChangesAsync();
        return (consumed, successor);
    }

    private UserSessionService CreateService(AppDbContext db, int graceSeconds = 5) => new(
        db,
        new MemoryCache(new MemoryCacheOptions()),
        _clock,
        Options.Create(new LoginProtectionOptions { RefreshReuseGraceSeconds = graceSeconds }));

    private AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(_databaseName).Options);

    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public ManualTimeProvider(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
