using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class SharedFixtureIsolationIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private readonly ApiWebApplicationFactory _factory;

    public SharedFixtureIsolationIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Tax_Code_Lookups_Should_Never_Leave_The_Test_Machine()
    {
        var configuration = _factory.Services.GetRequiredService<IConfiguration>();
        new Uri(configuration["VIETQR_API_BASE_URL"]!).IsLoopback.Should().BeTrue();

        using var scope = _factory.Services.CreateScope();
        var lookup = await scope.ServiceProvider.GetRequiredService<IVietQrClient>().LookupAsync("0109876543");

        lookup.Outcome.Should().Be(TaxCodeLookupOutcome.Unavailable);
    }

    [IntegrationFact]
    public async Task The_Shared_Fixture_Seller_Should_Stay_Cached_After_Another_Tenant_Cleans_Up()
    {
        await using (await UploadTestTenant.CreateAsync(_factory, "Shared Fixture", (ApiWebApplicationFactory.SharedSellerTaxCode, "TÊN KHÁC")))
        {
        }

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cached = await db.PartnerTaxCaches.AsNoTracking().SingleOrDefaultAsync(p => p.TaxCode == ApiWebApplicationFactory.SharedSellerTaxCode);

        cached.Should().NotBeNull();
        cached!.LegalName.Should().Be(ApiWebApplicationFactory.SharedSellerName);
    }
}
