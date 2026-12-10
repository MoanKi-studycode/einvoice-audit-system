using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Domain.ValueObjects;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class ApiWebApplicationFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        var vnCaCertsPath = LocateVnCaCertsDirectory();
        builder.ConfigureAppConfiguration((_, configBuilder) =>
        {
            var overrides = new Dictionary<string, string?>
            {
                // Deliberate, test-only override: integration tests must be deterministic and must not depend on
                // external Vietnamese CA OCSP/CRL endpoints. With NoCheck, CA_CHAIN is reported as WARNING
                // (CA_REVOCATION_NOT_CHECKED) — never PASS (issue #15). Production default is Online.
                ["CA_REVOCATION_MODE"] = "NoCheck"
            };
            if (vnCaCertsPath is not null)
            {
                overrides["VN_CA_CERTS_PATH"] = vnCaCertsPath;
            }

            configBuilder.AddInMemoryCollection(overrides);
        });

        builder.ConfigureServices(services =>
        {
            services.AddControllers()
                .AddApplicationPart(typeof(TestProbeController).Assembly);

            if (Environment.Version.Major >= 9)
            {
                services.AddTransient<IStartupFilter, RollForwardResponseBodyStartupFilter>();
            }
        });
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
        throw new DuplicateInvoiceException(new InvoiceKey("0312345678", "1", "C26MYY", "00000913"));
    }
}
