using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using EInvoiceAudit.Api.Services;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;

namespace EInvoiceAudit.Api.Extensions;

public static class DependencyInjection
{
    private const string SessionRevokedItemKey = "auth:session-revoked";

    public static IServiceCollection AddProductionSecretsGuard(this IServiceCollection services)
    {
        services.AddHostedService<ProductionSecretsStartupGuard>();
        services.AddOptions<SecretsEnforcementOptions>()
            .Configure<IHostEnvironment>((options, environment) =>
            {
                options.EnvironmentName = environment.EnvironmentName;
                options.EnforceProductionSecrets = ProductionSecretsGuard.IsProductionLike(environment.EnvironmentName);
            });
        return services;
    }

    public static IServiceCollection AddApiServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<HttpCurrentUser>();
        services.AddScoped<ICurrentUser>(sp =>
            sp.GetRequiredService<CurrentUserOverride>().User ?? sp.GetRequiredService<HttpCurrentUser>());
        services.AddHostedService<StartupInitializationService>();
        services.AddHostedService<EmailSyncWorker>();
        services.Configure<AuthCookieOptions>(options =>
            options.Secure = AuthCookieOptions.ParseSecure(configuration[AuthCookieOptions.SecureConfigurationKey]));
        services.AddHostedService<AuthCookieSecurityStartupCheck>();

        var jwtSecret = configuration["JWT_SECRET"]
            ?? throw new InvalidOperationException("JWT_SECRET configuration value is required.");
        var jwtIssuer = configuration["JWT_ISSUER"] ?? "EInvoiceAuditApi";
        var jwtAudience = configuration["JWT_AUDIENCE"] ?? "EInvoiceAuditWeb";

        services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwtIssuer,
                    ValidateAudience = true,
                    ValidAudience = jwtAudience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.Zero,
                    RoleClaimType = ClaimTypes.Role
                };

                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = ValidateAccessTokenSessionAsync,
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        if (context.Response.HasStarted)
                        {
                            return;
                        }

                        var sessionRevoked = context.HttpContext.Items.ContainsKey(SessionRevokedItemKey);
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        context.Response.ContentType = "application/problem+json";
                        var body = JsonSerializer.Serialize(new
                        {
                            type = "https://httpstatuses.com/401",
                            title = "Unauthorized",
                            status = 401,
                            detail = sessionRevoked
                                ? "The session has been revoked because the account was locked, deleted or its permissions changed. Please sign in again."
                                : "Authentication is required or access token is invalid.",
                            errorCode = sessionRevoked ? "SESSION_REVOKED" : "UNAUTHORIZED"
                        });
                        await context.Response.WriteAsync(body);
                    },
                    OnForbidden = async context =>
                    {
                        if (context.Response.HasStarted)
                        {
                            return;
                        }

                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        context.Response.ContentType = "application/problem+json";
                        var body = JsonSerializer.Serialize(new
                        {
                            type = "https://httpstatuses.com/403",
                            title = "Forbidden",
                            status = 403,
                            detail = "You do not have permission to perform this action.",
                            errorCode = "FORBIDDEN"
                        });
                        await context.Response.WriteAsync(body);
                    }
                };
            });

        services.AddAuthProtection(configuration);

        services.AddAuthorization(options =>
        {
            options.AddPolicy(AuthPolicies.RequireAdmin, policy =>
                policy.RequireRole(nameof(UserRole.ADMIN)));

            options.AddPolicy(AuthPolicies.RequireAccountantOrAdmin, policy =>
                policy.RequireRole(nameof(UserRole.ADMIN), nameof(UserRole.ACCOUNTANT)));

            options.AddPolicy(AuthPolicies.RequireAnyRole, policy =>
                policy.RequireRole(nameof(UserRole.ADMIN), nameof(UserRole.ACCOUNTANT), nameof(UserRole.OWNER)));
        });

        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "E-Invoice Audit & Reconciliation API",
                Version = "v1"
            });

            var bearerScheme = new OpenApiSecurityScheme
            {
                Name = "Authorization",
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                In = ParameterLocation.Header,
                Description = "Enter JWT Bearer access token"
            };

            options.AddSecurityDefinition("Bearer", bearerScheme);
            options.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                [new OpenApiSecurityScheme
                {
                    Reference = new OpenApiReference
                    {
                        Type = ReferenceType.SecurityScheme,
                        Id = "Bearer"
                    }
                }] = Array.Empty<string>()
            });
        });

        return services;
    }

    private static async Task ValidateAccessTokenSessionAsync(TokenValidatedContext context)
    {
        var principal = context.Principal;
        var tokenType = principal?.FindFirst(JwtTokenService.TokenTypeClaim)?.Value;
        if (principal is null || !string.Equals(tokenType, JwtTokenService.AccessTokenType, StringComparison.Ordinal))
        {
            context.Fail("Invalid token type.");
            return;
        }

        var sessionVersion = JwtTokenService.ReadSessionVersion(principal);
        if (!Guid.TryParse(principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out var userId) ||
            !Guid.TryParse(principal.FindFirst(JwtTokenService.CompanyIdClaim)?.Value, out var companyId) ||
            sessionVersion is null)
        {
            context.Fail("Invalid access token claims.");
            return;
        }

        UserRole? role = Enum.TryParse<UserRole>(principal.FindFirst(ClaimTypes.Role)?.Value, ignoreCase: false, out var parsedRole)
            ? parsedRole
            : null;

        var sessions = context.HttpContext.RequestServices.GetRequiredService<IUserSessionService>();
        var valid = await sessions.IsAccessTokenSessionValidAsync(
            userId,
            companyId,
            sessionVersion.Value,
            role,
            context.HttpContext.RequestAborted);

        if (!valid)
        {
            context.HttpContext.Items[SessionRevokedItemKey] = true;
            context.Fail("The session has been revoked.");
        }
    }
}
