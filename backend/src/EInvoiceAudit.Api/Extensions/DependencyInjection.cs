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
    public static IServiceCollection AddApiServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();
        services.AddHostedService<StartupInitializationService>();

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
                    OnTokenValidated = context =>
                    {
                        var tokenType = context.Principal?.FindFirst(JwtTokenService.TokenTypeClaim)?.Value;
                        if (!string.Equals(tokenType, JwtTokenService.AccessTokenType, StringComparison.Ordinal))
                        {
                            context.Fail("Invalid token type.");
                        }

                        return Task.CompletedTask;
                    },
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        if (context.Response.HasStarted)
                        {
                            return;
                        }

                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        context.Response.ContentType = "application/problem+json";
                        var body = JsonSerializer.Serialize(new
                        {
                            type = "https://httpstatuses.com/401",
                            title = "Unauthorized",
                            status = 401,
                            detail = "Authentication is required or access token is invalid.",
                            errorCode = "UNAUTHORIZED"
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
}
