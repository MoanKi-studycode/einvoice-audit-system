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

    [Fact]
    public async Task DbSeeder_Should_Be_Idempotent_And_Create_Default_Company_And_Admin()
    {
        // Trigger host startup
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

    [Fact]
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
                companyId = (await db.Companies.FirstAsync()).Id;
                adminId = (await db.Users.FirstAsync(u => u.Email == "admin@local.test")).Id;

                var first = CreateInvoice(companyId, invoiceNumber);
                db.Invoices.Add(first);
                await db.SaveChangesAsync();
                createdIds.Add(first.Id);
            }

            // Second active invoice with identical (company_id, seller_tax_code, template_code, serial_code, invoice_number)
            // MUST violate PostgreSQL partial unique index ux_invoices_unique_active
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

            // Soft-delete the first invoice -> inserting a new active invoice with same key MUST succeed
            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var existing = await db.Invoices.FirstAsync(i => i.Id == createdIds[0]);
                existing.IsDeleted = true;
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
            // Clean up synthetic integration-test rows only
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
        SerialCode = "C26MYY",
        InvoiceNumber = invoiceNumber,
        IssueDate = new DateOnly(2026, 11, 27),
        SellerTaxCode = "0312345678",
        SellerName = "Test Seller Co., Ltd",
        TotalBeforeTax = 100000m,
        TotalVat = 10000m,
        TotalAmount = 110000m,
        LifecycleStatus = LifecycleStatus.ORIGINAL,
        AuditStatus = AuditStatus.VERIFIED,
        IsDeleted = false
    };
}
