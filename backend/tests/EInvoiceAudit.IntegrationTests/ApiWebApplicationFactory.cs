using EInvoiceAudit.Api.Services;
using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Domain.ValueObjects;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.TestFixtures;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace EInvoiceAudit.IntegrationTests;

public class ApiWebApplicationFactory : WebApplicationFactory<Program>
{
    public const string TestClientIpHeader = "X-Test-Client-IP";
    public const string SharedSellerTaxCode = "099000000243";
    public const string SharedSellerName = "HỘ KINH DOANH MẪU THỊ GIẢ LẬP";

    private readonly string _trustedCaDirectory = Path.Combine(Path.GetTempPath(), "einvoice-it-ca-" + Guid.NewGuid().ToString("N"));
    private readonly string _trustedCqtCaDirectory = Path.Combine(Path.GetTempPath(), "einvoice-it-cqt-ca-" + Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        IntegrationInfrastructure.EnsureAvailable();
        builder.UseEnvironment("Development");

        var vnCaCertsPath = PrepareTrustedCaDirectory();
        var cqtCaCertsPath = PrepareTrustedCqtCaDirectory();
        builder.ConfigureAppConfiguration((_, configBuilder) =>
        {
            var overrides = new Dictionary<string, string?>
            {
                ["CA_REVOCATION_MODE"] = "NoCheck",
                ["AUTH_LOGIN_RATE_LIMIT_PER_MINUTE"] = "1000",
                ["AUTH_REFRESH_RATE_LIMIT_PER_MINUTE"] = "1000",
                ["VIETQR_API_BASE_URL"] = "http://127.0.0.1:9/v2/business",
                ["VIETQR_TIMEOUT_SECONDS"] = "1"
            };
            foreach (var (key, value) in AdditionalConfiguration())
            {
                overrides[key] = value;
            }
            overrides["VN_CA_CERTS_PATH"] = vnCaCertsPath;
            overrides["CQT_CA_CERTS_PATH"] = cqtCaCertsPath;

            configBuilder.AddInMemoryCollection(overrides);
        });

        builder.ConfigureTestServices(services =>
        {
            if (!RunsEmailSyncWorker)
            {
                var worker = services.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(EmailSyncWorker));
                services.Remove(worker);
            }
        });

        builder.ConfigureServices(services =>
        {
            services.AddControllers()
                .AddApplicationPart(typeof(TestProbeController).Assembly);
            services.AddTransient<IStartupFilter, TestClientIpStartupFilter>();

            if (Environment.Version.Major >= 9)
            {
                services.AddTransient<IStartupFilter, RollForwardResponseBodyStartupFilter>();
            }
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.ExecuteSqlInterpolated($"""
            INSERT INTO partner_tax_cache (tax_code, legal_name, address, raw_response_json, fetched_at, deleted)
            VALUES ({SharedSellerTaxCode}, {SharedSellerName}, {"Hà Nội"}, CAST({"{}"} AS jsonb), {DateTimeOffset.UtcNow}, FALSE)
            ON CONFLICT (tax_code) DO UPDATE SET legal_name = EXCLUDED.legal_name, address = EXCLUDED.address, fetched_at = EXCLUDED.fetched_at, deleted = FALSE
            """);
        return host;
    }

    protected virtual bool RunsEmailSyncWorker => false;

    protected virtual IReadOnlyDictionary<string, string?> AdditionalConfiguration() =>
        new Dictionary<string, string?>();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_trustedCaDirectory))
        {
            Directory.Delete(_trustedCaDirectory, recursive: true);
        }

        if (disposing && Directory.Exists(_trustedCqtCaDirectory))
        {
            Directory.Delete(_trustedCqtCaDirectory, recursive: true);
        }
    }

    private string PrepareTrustedCaDirectory()
    {
        Directory.CreateDirectory(_trustedCaDirectory);
        if (LocateVnCaCertsDirectory() is { } repositoryCaDirectory)
        {
            foreach (var source in Directory.EnumerateFiles(repositoryCaDirectory, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(_trustedCaDirectory, Path.GetRelativePath(repositoryCaDirectory, source));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, target);
            }
        }

        File.WriteAllBytes(Path.Combine(_trustedCaDirectory, "einvoice-audit-test-root.cer"), TestPki.SharedRootCertificateBytes);
        return _trustedCaDirectory;
    }

    private string PrepareTrustedCqtCaDirectory()
    {
        Directory.CreateDirectory(_trustedCqtCaDirectory);
        File.WriteAllBytes(Path.Combine(_trustedCqtCaDirectory, "einvoice-audit-test-cqt-root.cer"), TestPki.SharedCqtRootCertificateBytes);
        return _trustedCqtCaDirectory;
    }

    private static string? LocateVnCaCertsDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "certs", "vn-ca");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private sealed class TestClientIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    if (context.Request.Headers.TryGetValue(TestClientIpHeader, out var raw) &&
                        System.Net.IPAddress.TryParse(raw.ToString(), out var clientIp))
                    {
                        context.Connection.RemoteIpAddress = clientIp;
                    }

                    await nextMiddleware();
                });

                next(app);
            };
        }
    }

    private sealed class RollForwardResponseBodyStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    var originalFeature = context.Features.Get<IHttpResponseBodyFeature>();
                    if (originalFeature is not null)
                    {
                        var streamFeature = new StreamResponseBodyFeature(originalFeature.Stream);
                        context.Features.Set<IHttpResponseBodyFeature>(streamFeature);
                        try
                        {
                            await nextMiddleware();
                            await streamFeature.CompleteAsync();
                        }
                        finally
                        {
                            context.Features.Set(originalFeature);
                        }
                    }
                    else
                    {
                        await nextMiddleware();
                    }
                });

                next(app);
            };
        }
    }
}

[ApiController]
public sealed class TestProbeController : ControllerBase
{
    [HttpGet("/test-rbac/admin-only")]
    [Authorize(Policy = AuthPolicies.RequireAdmin)]
    public IActionResult AdminOnly() => Ok(new { scope = "admin" });

    [HttpGet("/test-rbac/accountant-or-admin")]
    [Authorize(Policy = AuthPolicies.RequireAccountantOrAdmin)]
    public IActionResult AccountantOrAdmin() => Ok(new { scope = "accountant" });

    [HttpGet("/test-errors/duplicate")]
    [AllowAnonymous]
    public IActionResult ThrowDuplicate()
    {
        throw new DuplicateInvoiceException(new InvoiceKey("0312345678", "1", "C26MGL", "00090913"));
    }
}
