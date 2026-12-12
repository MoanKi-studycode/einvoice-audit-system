using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace EInvoiceAudit.Infrastructure.Security;

public sealed class JwtTokenService : IJwtTokenService
{
    public const string TokenTypeClaim = "token_type";
    public const string CompanyIdClaim = "company_id";
    public const string SessionVersionClaim = "sv";
    public const string AccessTokenType = "access";
    public const string RefreshTokenType = "refresh";

    private const int PruneBatchSize = 500;

    private readonly JwtOptions _options;
    private readonly SymmetricSecurityKey _signingKey;
    private readonly IAppDbContext _dbContext;

    public JwtTokenService(IOptions<JwtOptions> options, IAppDbContext dbContext)
    {
        _options = options.Value;
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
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
            new(SessionVersionClaim, user.SessionVersion.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer32),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };

        var token = CreateSignedJwt(claims, now, expires);
        return new AccessTokenResult(token, _options.AccessTokenMinutes * 60);
    }

    public RefreshTokenResult GenerateRefreshToken(User user) =>
        GenerateRefreshToken(user, CreateRefreshRotation());

    public RefreshRotation CreateRefreshRotation()
    {
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return new RefreshRotation(
            Guid.NewGuid().ToString("N"),
            issuedAt,
            issuedAt.AddDays(_options.RefreshTokenDays));
    }

    public RefreshTokenResult GenerateRefreshToken(User user, RefreshRotation rotation)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(rotation);

        var jti = rotation.Jti;
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(CompanyIdClaim, user.CompanyId.ToString()),
            new(TokenTypeClaim, RefreshTokenType),
            new(SessionVersionClaim, user.SessionVersion.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer32),
            new(JwtRegisteredClaimNames.Jti, jti)
        };

        var token = CreateSignedJwt(claims, rotation.IssuedAtUtc, rotation.ExpiresAtUtc);
        return new RefreshTokenResult(token, jti, rotation.ExpiresAtUtc);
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

            var sessionVersion = ReadSessionVersion(principal);
            if (sessionVersion is null)
            {
                return null;
            }

            var expiresAtUtc = new DateTimeOffset(DateTime.SpecifyKind(jwt.ValidTo, DateTimeKind.Utc));
            return new RefreshTokenClaims(userId, companyId, jti, expiresAtUtc, sessionVersion.Value);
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

    public async Task RevokeRefreshTokenAsync(
        string jti,
        Guid userId,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(jti))
        {
            return;
        }

        var normalizedJti = jti.Trim();
        var now = DateTimeOffset.UtcNow;

        var expiredTokens = await _dbContext.RevokedRefreshTokens
            .Where(x => x.ExpiresAt <= now)
            .OrderBy(x => x.ExpiresAt)
            .Take(PruneBatchSize)
            .ToListAsync(cancellationToken);

        if (expiredTokens.Count > 0)
        {
            _dbContext.RevokedRefreshTokens.RemoveRange(expiredTokens);
        }

        var shouldInsert = expiresAtUtc > now &&
            !await _dbContext.RevokedRefreshTokens
                .AsNoTracking()
                .AnyAsync(x => x.Jti == normalizedJti, cancellationToken);

        if (shouldInsert)
        {
            _dbContext.RevokedRefreshTokens.Add(new RevokedRefreshToken
            {
                Jti = normalizedJti,
                UserId = userId,
                ExpiresAt = expiresAtUtc,
                RevokedAt = now
            });
        }

        if (expiredTokens.Count > 0 || shouldInsert)
        {
            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (IsDuplicateKeyException(ex))
            {
            }
        }
    }

    public async Task<bool> IsRefreshTokenRevokedAsync(
        string jti,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(jti))
        {
            return true;
        }

        var normalizedJti = jti.Trim();
        return await _dbContext.RevokedRefreshTokens
            .AsNoTracking()
            .AnyAsync(x => x.Jti == normalizedJti, cancellationToken);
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

    public static int? ReadSessionVersion(ClaimsPrincipal principal)
    {
        var raw = principal.FindFirst(SessionVersionClaim)?.Value;
        if (raw is null)
        {
            return 0;
        }

        return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : null;
    }

    private static bool IsDuplicateKeyException(DbUpdateException ex) =>
        ex.InnerException is PostgresException pgEx &&
        string.Equals(pgEx.SqlState, PostgresErrorCodes.UniqueViolation, StringComparison.Ordinal);
}
