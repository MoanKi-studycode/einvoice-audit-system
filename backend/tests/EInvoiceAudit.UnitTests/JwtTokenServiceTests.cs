using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public class JwtTokenServiceTests
{
    private static JwtTokenService CreateService()
    {
        var options = Options.Create(new JwtOptions
        {
            Secret = "unit_test_secret_key_that_is_at_least_32_bytes_long!",
            Issuer = "EInvoiceAuditApi",
            Audience = "EInvoiceAuditWeb",
            AccessTokenMinutes = 30,
            RefreshTokenDays = 7
        });
        return new JwtTokenService(options);
    }

    private static User CreateTestUser(UserRole role = UserRole.ADMIN) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = Guid.NewGuid(),
        Email = "tester@local.test",
        FullName = "Test User",
        Role = role,
        IsActive = true
    };

    [Fact]
    public void GenerateAccessToken_Should_Include_Expected_Claims_And_Expiry()
    {
        var service = CreateService();
        var user = CreateTestUser(UserRole.ACCOUNTANT);

        var result = service.GenerateAccessToken(user);

        result.ExpiresInSeconds.Should().Be(1800);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(result.Token);
        jwt.Issuer.Should().Be("EInvoiceAuditApi");
        jwt.Audiences.Should().Contain("EInvoiceAuditWeb");
        jwt.Claims.First(c => c.Type == JwtRegisteredClaimNames.Sub).Value.Should().Be(user.Id.ToString());
        jwt.Claims.First(c => c.Type == JwtTokenService.CompanyIdClaim).Value.Should().Be(user.CompanyId.ToString());
        jwt.Claims.First(c => c.Type == ClaimTypes.Role).Value.Should().Be("ACCOUNTANT");
        jwt.Claims.First(c => c.Type == JwtTokenService.TokenTypeClaim).Value.Should().Be("access");
    }

    [Fact]
    public void RefreshToken_Should_Validate_And_Support_Revocation()
    {
        var service = CreateService();
        var user = CreateTestUser();

        var refresh = service.GenerateRefreshToken(user);
        var claims = service.ValidateRefreshToken(refresh.Token);

        claims.Should().NotBeNull();
        claims!.UserId.Should().Be(user.Id);
        claims.CompanyId.Should().Be(user.CompanyId);
        claims.Jti.Should().Be(refresh.Jti);
        service.IsRefreshTokenRevoked(claims.Jti).Should().BeFalse();

        service.RevokeRefreshToken(claims.Jti, claims.ExpiresAtUtc);
        service.IsRefreshTokenRevoked(claims.Jti).Should().BeTrue();
    }

    [Fact]
    public void ValidateRefreshToken_Should_Reject_AccessToken()
    {
        var service = CreateService();
        var user = CreateTestUser();

        var access = service.GenerateAccessToken(user);

        service.ValidateRefreshToken(access.Token).Should().BeNull();
    }

    [Fact]
    public void Constructor_Should_Reject_Short_Secret()
    {
        var options = Options.Create(new JwtOptions { Secret = "too_short" });
        var act = () => new JwtTokenService(options);

        act.Should().Throw<InvalidOperationException>();
    }
}
