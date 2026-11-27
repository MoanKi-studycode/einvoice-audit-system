using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Entities;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace EInvoiceAudit.Infrastructure.Security;

public sealed class JwtTokenService : IJwtTokenService
{
    public const string TokenTypeClaim = "token_type";
    public const string CompanyIdClaim = "company_id";
    public const string AccessTokenType = "access";
    public const string RefreshTokenType = "refresh";

    private readonly JwtOptions _options;
    private readonly SymmetricSecurityKey _signingKey;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _revokedRefreshTokens = new();

    public JwtTokenService(IOptions<JwtOptions> options)
    {
        _options = options.Value;
        if (string.IsNullOrWhiteSpace(_options.Secret) || Encoding.UTF8.GetByteCount(_options.Secret) < 32)
        {
            throw new InvalidOperationException("JWT_SECRET must be configured with at least 32 bytes.");
        }

        _signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.Secret));
    }

    public AccessTokenResult GenerateAccessToken(User user)
    {
        var now = DateTimeOffset.UtcNow;
        var expires = now.AddMinutes(_options.AccessTokenMinutes);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(JwtRegisteredClaimNames.Name, user.FullName),
            new(ClaimTypes.Role, user.Role.ToString()),
            new("role", user.Role.ToString()),
            new(CompanyIdClaim, user.CompanyId.ToString()),
            new(TokenTypeClaim, AccessTokenType),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };

        var token = CreateSignedJwt(claims, now, expires);
        return new AccessTokenResult(token, _options.AccessTokenMinutes * 60);
    }

    public RefreshTokenResult GenerateRefreshToken(User user)
    {
        var now = DateTimeOffset.UtcNow;
        var expires = now.AddDays(_options.RefreshTokenDays);
        var jti = Guid.NewGuid().ToString("N");

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(CompanyIdClaim, user.CompanyId.ToString()),
            new(TokenTypeClaim, RefreshTokenType),
            new(JwtRegisteredClaimNames.Jti, jti)
        };

        var token = CreateSignedJwt(claims, now, expires);
        return new RefreshTokenResult(token, jti, expires);
    }

    public RefreshTokenClaims? ValidateRefreshToken(string refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return null;
        }

        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = _options.Issuer,
            ValidateAudience = true,
            ValidAudience = _options.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = _signingKey,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero
        };

        try
        {
            var principal = handler.ValidateToken(refreshToken, parameters, out var validatedToken);
            if (validatedToken is not JwtSecurityToken jwt ||
                !string.Equals(jwt.Header.Alg, SecurityAlgorithms.HmacSha256, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var tokenType = principal.FindFirst(TokenTypeClaim)?.Value;
            if (!string.Equals(tokenType, RefreshTokenType, StringComparison.Ordinal))
            {
                return null;
            }

            var sub = principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
            var companyIdRaw = principal.FindFirst(CompanyIdClaim)?.Value;
            var jti = principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;

            if (!Guid.TryParse(sub, out var userId) ||
                !Guid.TryParse(companyIdRaw, out var companyId) ||
                string.IsNullOrWhiteSpace(jti))
            {
                return null;
            }

            var expiresAtUtc = new DateTimeOffset(DateTime.SpecifyKind(jwt.ValidTo, DateTimeKind.Utc));
            return new RefreshTokenClaims(userId, companyId, jti, expiresAtUtc);
        }
        catch (SecurityTokenException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public void RevokeRefreshToken(string jti, DateTimeOffset expiresAtUtc)
    {
        if (string.IsNullOrWhiteSpace(jti))
        {
            return;
        }

        PruneExpiredRevocations();
        _revokedRefreshTokens[jti] = expiresAtUtc;
    }

    public bool IsRefreshTokenRevoked(string jti)
    {
        if (string.IsNullOrWhiteSpace(jti))
        {
            return true;
        }

        PruneExpiredRevocations();
        return _revokedRefreshTokens.ContainsKey(jti);
    }

    private string CreateSignedJwt(IEnumerable<Claim> claims, DateTimeOffset issuedAtUtc, DateTimeOffset expiresAtUtc)
    {
        var credentials = new SigningCredentials(_signingKey, SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: issuedAtUtc.UtcDateTime,
            expires: expiresAtUtc.UtcDateTime,
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private void PruneExpiredRevocations()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in _revokedRefreshTokens)
        {
            if (entry.Value <= now)
            {
                _revokedRefreshTokens.TryRemove(entry.Key, out _);
            }
        }
    }
}
