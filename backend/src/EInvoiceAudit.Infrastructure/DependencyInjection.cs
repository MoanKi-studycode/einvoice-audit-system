using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.Infrastructure.Security;
using EInvoiceAudit.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Minio;

namespace EInvoiceAudit.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = BuildPostgresConnectionString(configuration);

        services.AddDbContext<AppDbContext>(options =>
        {
            options.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName);
            });
            options.UseSnakeCaseNamingConvention();
        });

        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<DbSeeder>();
        services.AddScoped<IAuditLogService, AuditLogService>();

        services.Configure<JwtOptions>(options =>
        {
            options.Secret = configuration["JWT_SECRET"]
                ?? throw new InvalidOperationException("JWT_SECRET configuration value is required.");
            options.Issuer = configuration["JWT_ISSUER"] ?? "EInvoiceAuditApi";
            options.Audience = configuration["JWT_AUDIENCE"] ?? "EInvoiceAuditWeb";
            options.AccessTokenMinutes = int.TryParse(configuration["JWT_ACCESS_TOKEN_MINUTES"], out var accessMins)
                ? accessMins
                : 30;
            options.RefreshTokenDays = int.TryParse(configuration["JWT_REFRESH_TOKEN_DAYS"], out var refreshDays)
                ? refreshDays
                : 7;
        });

        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton<IJwtTokenService, JwtTokenService>();

        services.Configure<MinioOptions>(options =>
        {
            options.Endpoint = configuration["MINIO_ENDPOINT"] ?? "localhost:9000";
            options.AccessKey = configuration["MINIO_ACCESS_KEY"] ?? "minioadmin";
            options.SecretKey = configuration["MINIO_SECRET_KEY"] ?? "change_me_minio_secret";
            options.Bucket = configuration["MINIO_BUCKET"] ?? "einvoice-files";
            options.UseSsl = bool.TryParse(configuration["MINIO_USE_SSL"], out var useSsl) && useSsl;
        });

        services.AddSingleton<IMinioClient>(sp =>
        {
            var minioOptions = sp.GetRequiredService<IOptions<MinioOptions>>().Value;
            var client = new MinioClient()
                .WithEndpoint(minioOptions.Endpoint)
                .WithCredentials(minioOptions.AccessKey, minioOptions.SecretKey);

            if (minioOptions.UseSsl)
            {
                client = client.WithSSL();
            }

            return client.Build();
        });

        services.AddSingleton<IFileStorage, MinioFileStorageService>();

        return services;
    }

    public static string BuildPostgresConnectionString(IConfiguration configuration)
    {
        var explicitConnection = configuration.GetConnectionString("DefaultConnection");
        if (!string.IsNullOrWhiteSpace(explicitConnection))
        {
            return explicitConnection;
        }

        var host = configuration["POSTGRES_HOST"] ?? "localhost";
        var port = configuration["POSTGRES_PORT"] ?? "5432";
        var db = configuration["POSTGRES_DB"] ?? "einvoice_audit";
        var user = configuration["POSTGRES_USER"] ?? "einvoice_user";
        var password = configuration["POSTGRES_PASSWORD"] ?? "change_me_strong_password";

        return $"Host={host};Port={port};Database={db};Username={user};Password={password};Include Error Detail=true";
    }
}
