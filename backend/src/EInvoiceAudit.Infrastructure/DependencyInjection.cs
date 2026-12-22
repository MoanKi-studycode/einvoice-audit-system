using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Application.Features.EmailSync;
using EInvoiceAudit.Infrastructure.Email;
using EInvoiceAudit.Infrastructure.Excel;
using EInvoiceAudit.Infrastructure.External;
using EInvoiceAudit.Infrastructure.Pdf;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.Infrastructure.Persistence.Interceptors;
using EInvoiceAudit.Infrastructure.Security;
using EInvoiceAudit.Infrastructure.Storage;
using EInvoiceAudit.Infrastructure.XmlAudit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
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

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<InvoiceVndTotalsSaveChangesInterceptor>();
        services.AddScoped<AuditableEntitySaveChangesInterceptor>();
        services.AddScoped<ApplicationReferentialIntegrityInterceptor>();

        services.AddDbContext<AppDbContext>((serviceProvider, options) =>
        {
            options.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName);
            });
            options.UseSnakeCaseNamingConvention();
            options.ReplaceService<IMigrationsSqlGenerator, NoPhysicalForeignKeyMigrationsSqlGenerator>();
            options.AddInterceptors(
                serviceProvider.GetRequiredService<InvoiceVndTotalsSaveChangesInterceptor>(),
                serviceProvider.GetRequiredService<AuditableEntitySaveChangesInterceptor>(),
                serviceProvider.GetRequiredService<ApplicationReferentialIntegrityInterceptor>());
        });

        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddOptions<SecretsEnforcementOptions>();
        services.AddScoped<DbSeeder>();
        services.AddScoped<DatabaseInitializer>();
        services.AddScoped<IAuditLogService, AuditLogService>();
        services.AddScoped<IPartnerTaxCacheRepository, PartnerTaxCacheRepository>();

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

        services.Configure<LoginProtectionOptions>(options => LoginProtectionOptionsSetup.Bind(options, configuration));
        services.AddMemoryCache();
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddScoped<IJwtTokenService, JwtTokenService>();
        services.AddScoped<IUserSessionService, UserSessionService>();
        services.AddScoped<ILoginThrottleService, PostgresLoginThrottleService>();
        services.AddSingleton<IDataMaskingService, DataMaskingService>();
        services.AddSingleton<IGdtExcelParser, GdtExcelParser>();
        services.AddSingleton<IGdtZipXmlParser, GdtZipXmlParser>();
        services.AddSingleton<IExcelReportGenerator, ClosedXmlReportService>();

        services.Configure<UploadLimitsOptions>(options =>
        {
            var maxFileMb = long.TryParse(configuration["UPLOAD_MAX_FILE_MB"], out var fileMb) ? fileMb : 10L;
            var maxZipMb = long.TryParse(configuration["UPLOAD_MAX_ZIP_UNCOMPRESSED_MB"], out var zipMb) ? zipMb : 50L;
            var maxEntries = int.TryParse(configuration["UPLOAD_MAX_ZIP_ENTRIES"], out var entries) ? entries : 200;
            var maxBatchFiles = int.TryParse(configuration["UPLOAD_MAX_BATCH_FILES"], out var batchFiles) && batchFiles > 0
                ? batchFiles
                : 500;
            var maxBatchMb = long.TryParse(configuration["UPLOAD_MAX_BATCH_UNCOMPRESSED_MB"], out var batchMb) && batchMb > 0
                ? batchMb
                : 200L;

            options.MaxFileBytes = maxFileMb * 1024L * 1024L;
            options.MaxZipUncompressedBytes = maxZipMb * 1024L * 1024L;
            options.MaxZipEntries = maxEntries;
            options.MaxBatchFiles = maxBatchFiles;
            options.MaxBatchUncompressedBytes = maxBatchMb * 1024L * 1024L;
        });
        services.AddSingleton<IFileSecurityGuard, FileSecurityGuard>();

        services.Configure<SignatureVerifierOptions>(options =>
        {
            options.VnCaCertsPath = configuration["VN_CA_CERTS_PATH"] ?? "/app/certs/vn-ca";
            options.CqtCaCertsPath = configuration["CQT_CA_CERTS_PATH"] ?? "/app/certs/cqt-ca";
            options.PinnedCrlsPath = configuration["CA_CRL_PINNED_PATH"] ?? "/app/certs/crl";
            options.CrlArchivePath = configuration["CA_CRL_ARCHIVE_PATH"] ?? "/app/data/crl-archive";
            var cqtSignerNames = (configuration["CQT_SIGNER_NAMES"] ?? string.Empty)
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (cqtSignerNames.Length > 0)
            {
                options.CqtSignerNames = cqtSignerNames;
            }
            var rawRevocationMode = configuration["CA_REVOCATION_MODE"];
            if (!string.IsNullOrWhiteSpace(rawRevocationMode))
            {
                if (!Enum.TryParse<System.Security.Cryptography.X509Certificates.X509RevocationMode>(
                        rawRevocationMode.Trim(),
                        ignoreCase: true,
                        out var revocationMode) ||
                    !Enum.IsDefined(revocationMode))
                {
                    throw new InvalidOperationException(
                        $"Invalid CA_REVOCATION_MODE '{rawRevocationMode}'. Allowed values: Online, Offline, NoCheck.");
                }

                options.RevocationMode = revocationMode;
            }

            if (int.TryParse(configuration["CA_REVOCATION_TIMEOUT_SECONDS"], out var revocationTimeoutSeconds) &&
                revocationTimeoutSeconds > 0)
            {
                options.RevocationTimeoutSeconds = revocationTimeoutSeconds;
            }
        });
        services.AddSingleton<ITrustedCaStore, FileSystemTrustedCaStore>();
        services.AddSingleton<IRevocationDataSource, HttpRevocationDataSource>();
        services.AddSingleton<ICrlArchive, FileSystemCrlArchive>();
        services.AddSingleton<ICrlSnapshotProvider, CrlSnapshotProvider>();
        services.AddSingleton<IEvidenceReportRenderer, PdfEvidenceReportRenderer>();
        services.AddSingleton<IEvidenceTimestampProvider, NoEvidenceTimestampProvider>();
        services.AddSingleton<IHistoricalRevocationChecker, HistoricalRevocationChecker>();
        services.AddSingleton<ICertificateChainValidator, CertificateChainValidator>();
        services.AddSingleton<ICqtCertificateValidator>(sp =>
        {
            var signatureOptions = sp.GetRequiredService<IOptions<SignatureVerifierOptions>>();
            var cqtStore = new FileSystemTrustedCaStore(
                signatureOptions.Value.CqtCaCertsPath,
                FileSystemTrustedCaStore.CqtCaStoreName,
                sp.GetRequiredService<ILogger<FileSystemTrustedCaStore>>());
            return new CqtCertificateValidator(cqtStore, signatureOptions, sp.GetRequiredService<ILogger<CqtCertificateValidator>>());
        });
        services.AddSingleton<IXmlInvoiceParser, XmlInvoiceParser>();
        services.AddSingleton<IXmlSignatureVerifier, XmlSignatureVerifier>();
        services.AddSingleton<IMathRuleEngine, MathRuleEngine>();

        services.Configure<VietQrOptions>(options =>
        {
            options.BaseUrl = configuration["VIETQR_API_BASE_URL"] ?? "https://api.vietqr.io/v2/business";
            options.TimeoutSeconds = int.TryParse(configuration["VIETQR_TIMEOUT_SECONDS"], out var timeout) ? timeout : 5;
        });
        services.AddHttpClient<IVietQrClient, VietQrTaxCodeClient>();

        services.AddSingleton<ISecretProtector>(_ => new AesGcmSecretProtector(new EmailCredentialOptions
        {
            Key = configuration["EMAIL_CREDENTIAL_KEY"]
        }));
        services.AddSingleton(_ => new EmailSyncOptions
        {
            AllowPrivateHosts = bool.TryParse(configuration["EMAIL_SYNC_ALLOW_PRIVATE_HOSTS"], out var allowPrivateHosts) && allowPrivateHosts,
            ExtraCaPath = configuration["EMAIL_SYNC_EXTRA_CA_PATH"],
            ConnectTimeoutSeconds = int.TryParse(configuration["EMAIL_SYNC_CONNECT_TIMEOUT_SECONDS"], out var connectTimeout) ? connectTimeout : 15
        });
        services.AddSingleton(_ => new EmailSyncRunOptions
        {
            SchedulerEnabled = bool.TryParse(configuration["EMAIL_SYNC_ENABLED"], out var syncEnabled) && syncEnabled,
            MaxMessagesPerRun = int.TryParse(configuration["EMAIL_SYNC_MAX_MESSAGES_PER_RUN"], out var maxMessages) && maxMessages > 0 ? maxMessages : 200,
            MaxMessageBytes = (long.TryParse(configuration["EMAIL_SYNC_MAX_MESSAGE_MB"], out var maxMb) && maxMb > 0 ? maxMb : 25) * 1024 * 1024
        });
        services.AddSingleton<IImapMailboxClient, MailKitImapMailboxClient>();
        services.AddSingleton<IEmailAttachmentExtractor, MimeKitAttachmentExtractor>();
        services.AddSingleton<IEmailSyncQueue, ChannelEmailSyncQueue>();
        services.AddSingleton<IEmailSyncLock>(_ => new PostgresEmailSyncLock(connectionString));

        services.AddSingleton<IPdfParser, PdfPigInvoiceExtractor>();
        services.AddSingleton<IPdfXmlCrossChecker, PdfXmlCrossChecker>();
        services.AddScoped<IXmlAuditEngine, XmlAuditEngine>();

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
