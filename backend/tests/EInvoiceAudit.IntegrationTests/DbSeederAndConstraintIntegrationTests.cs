using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace EInvoiceAudit.IntegrationTests;

public class DbSeederAndConstraintIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private readonly ApiWebApplicationFactory _factory;

    public DbSeederAndConstraintIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private const string TemporaryDatabasePrefix = "einvoice_test_";

    [IntegrationFact]
    public async Task Concurrent_Initialization_Of_An_Empty_Database_Should_Serialize_Migrations_And_Seed_A_Single_Admin()
    {
        using var _ = _factory.CreateClient();
        var temporaryConnectionString = BuildTemporaryDatabaseConnectionString();

        try
        {
            var runs = Enumerable.Range(0, 6).Select(async _ =>
            {
                using var scope = _factory.Services.CreateScope();
                scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.SetConnectionString(temporaryConnectionString);
                await scope.ServiceProvider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
            }).ToList();

            await FluentActions.Awaiting(() => Task.WhenAll(runs)).Should().NotThrowAsync();

            using var verifyScope = _factory.Services.CreateScope();
            var db = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Database.SetConnectionString(temporaryConnectionString);
            (await ReadCurrentDatabaseNameAsync(db)).Should().StartWith(TemporaryDatabasePrefix);
            (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
            (await db.Companies.CountAsync()).Should().Be(1);
            (await db.Users.CountAsync(u => u.Email.ToLower() == "admin@local.test")).Should().Be(1);
        }
        finally
        {
            await DropTemporaryDatabaseAsync(temporaryConnectionString);
        }
    }

    private string BuildTemporaryDatabaseConnectionString()
    {
        using var scope = _factory.Services.CreateScope();
        var current = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.GetConnectionString();
        var builder = new NpgsqlConnectionStringBuilder(current)
        {
            Database = TemporaryDatabasePrefix + Guid.NewGuid().ToString("N")
        };
        return builder.ConnectionString;
    }

    private async Task DropTemporaryDatabaseAsync(string temporaryConnectionString)
    {
        var configuredName = new NpgsqlConnectionStringBuilder(temporaryConnectionString).Database;
        if (configuredName is null || !configuredName.StartsWith(TemporaryDatabasePrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Refusing to drop database '{configuredName}': it is not a temporary '{TemporaryDatabasePrefix}' database.");
        }

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.SetConnectionString(temporaryConnectionString);
        if (!await db.Database.CanConnectAsync())
        {
            return;
        }

        var connectedName = await ReadCurrentDatabaseNameAsync(db);
        if (!string.Equals(connectedName, configuredName, StringComparison.Ordinal) ||
            !connectedName.StartsWith(TemporaryDatabasePrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Refusing to drop database: connected to '{connectedName}', expected temporary database '{configuredName}'.");
        }

        await db.Database.EnsureDeletedAsync();
    }

    private static async Task<string> ReadCurrentDatabaseNameAsync(AppDbContext db) =>
        await db.Database.SqlQueryRaw<string>("SELECT current_database() AS \"Value\"").SingleAsync();

    [IntegrationFact]
    public async Task DbSeeder_Should_Be_Idempotent_And_Create_Default_Company_And_Admin()
    {
        using var _ = _factory.CreateClient();

        using var scope = _factory.Services.CreateScope();
        var seeder = scope.ServiceProvider.GetRequiredService<DbSeeder>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await seeder.SeedAsync();
        await seeder.SeedAsync();

        var companiesCount = await db.Companies.CountAsync();
        companiesCount.Should().BeGreaterThanOrEqualTo(1);

        var admins = await db.Users
            .Where(u => u.Email.ToLower() == "admin@local.test")
            .ToListAsync();

        admins.Should().HaveCount(1);
        admins[0].Role.Should().Be(UserRole.ADMIN);
        admins[0].IsActive.Should().BeTrue();
    }

    [IntegrationFact]
    public async Task UniqueActiveIndex_Should_Block_Active_Duplicate_But_Allow_Reinsert_After_SoftDelete()
    {
        using var _ = _factory.CreateClient();
        var invoiceNumber = $"T{Random.Shared.Next(1000000, 9999999)}";
        var createdIds = new List<Guid>();

        try
        {
            Guid companyId;
            Guid adminId;

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var seededAdmin = await db.Users.FirstAsync(u => u.Email == "admin@local.test");
                companyId = seededAdmin.CompanyId;
                adminId = seededAdmin.Id;

                var first = CreateInvoice(companyId, invoiceNumber);
                db.Invoices.Add(first);
                await db.SaveChangesAsync();
                createdIds.Add(first.Id);
            }

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var duplicate = CreateInvoice(companyId, invoiceNumber);
                db.Invoices.Add(duplicate);

                var act = () => db.SaveChangesAsync();
                var exception = await act.Should().ThrowAsync<DbUpdateException>();
                var pgEx = exception.Which.InnerException.Should().BeOfType<PostgresException>().Subject;
                pgEx.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
                pgEx.ConstraintName.Should().Be("ux_invoices_unique_active");
            }

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var existing = await db.Invoices.FirstAsync(i => i.Id == createdIds[0]);
                existing.Deleted = true;
                existing.DeletedReason = "Integration test soft-delete verification";
                existing.DeletedBy = adminId;
                existing.DeletedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync();

                var reinserted = CreateInvoice(companyId, invoiceNumber);
                db.Invoices.Add(reinserted);
                await db.SaveChangesAsync();
                createdIds.Add(reinserted.Id);
            }

            createdIds.Should().HaveCount(2);
        }
        finally
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var toClean = await db.Invoices.Where(i => createdIds.Contains(i.Id)).ToListAsync();
            db.Invoices.RemoveRange(toClean);
            await db.SaveChangesAsync();
        }
    }

    private static Invoice CreateInvoice(Guid companyId, string invoiceNumber) => new()
    {
        CompanyId = companyId,
        Direction = InvoiceDirection.INPUT,
        TemplateCode = "2",
        SerialCode = "C26MGL",
        InvoiceNumber = invoiceNumber,
        IssueDate = new DateOnly(2026, 11, 27),
        SellerTaxCode = "0312345678",
        SellerName = "Test Seller Co., Ltd",
        TotalBeforeTax = 100000m,
        TotalVat = 10000m,
        TotalAmount = 110000m,
        LifecycleStatus = LifecycleStatus.ORIGINAL,
        AuditStatus = AuditStatus.VERIFIED,
        Deleted = false
    };
}
