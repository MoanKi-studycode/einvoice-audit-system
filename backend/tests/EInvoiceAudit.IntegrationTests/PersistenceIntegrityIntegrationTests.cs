using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class PersistenceIntegrityIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string TestPassword = "TestPass@123";

    private readonly ApiWebApplicationFactory _factory;

    public PersistenceIntegrityIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Database_Should_Not_Contain_Any_Physical_Foreign_Key()
    {
        using var client = _factory.CreateClient();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var foreignKeyNames = await db.Database
            .SqlQueryRaw<string>("SELECT conname::text AS \"Value\" FROM pg_constraint WHERE contype = 'f'")
            .ToListAsync();

        foreignKeyNames.Should().BeEmpty();
    }

    [IntegrationFact]
    public async Task Raw_Delete_Of_Invoice_Row_Should_Not_Cascade_To_Files_Or_Audit_Checks()
    {
        using var client = _factory.CreateClient();
        var fixture = await CreateCompanyWithAdminAsync();

        try
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var invoice = BuildInvoice(fixture.CompanyId);
            var file = new InvoiceFile
            {
                InvoiceId = invoice.Id,
                FileType = InvoiceFileType.XML,
                OriginalFilename = "cascade-probe.xml",
                ObjectKey = $"tests/{Guid.NewGuid():N}.xml",
                Sha256Hash = new string('a', 64),
                FileSizeBytes = 10,
                UploadedBy = fixture.UserId
            };
            var check = new AuditCheck
            {
                InvoiceId = invoice.Id,
                CheckCode = AuditCheckCode.SIGNATURE,
                Status = AuditCheckStatus.PASS,
                Message = "cascade probe"
            };
            invoice.Files.Add(file);
            invoice.AuditChecks.Add(check);
            db.Invoices.Add(invoice);
            await db.SaveChangesAsync();

            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoices WHERE id = {invoice.Id}");

            var remainingFiles = await db.InvoiceFiles.IgnoreQueryFilters().AsNoTracking().CountAsync(f => f.InvoiceId == invoice.Id);
            var remainingChecks = await db.AuditChecks.IgnoreQueryFilters().AsNoTracking().CountAsync(c => c.InvoiceId == invoice.Id);
            remainingFiles.Should().Be(1);
            remainingChecks.Should().Be(1);

            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoice_files WHERE invoice_id = {invoice.Id}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_checks WHERE invoice_id = {invoice.Id}");
        }
        finally
        {
            await PurgeCompanyAsync(fixture);
        }
    }

    [IntegrationFact]
    public async Task Removing_An_Auditable_Entity_Should_Persist_As_Soft_Delete_And_Be_Hidden_By_Query_Filter()
    {
        using var client = _factory.CreateClient();
        var fixture = await CreateCompanyWithAdminAsync();

        try
        {
            var invoice = BuildInvoice(fixture.CompanyId);
            var check = new AuditCheck
            {
                InvoiceId = invoice.Id,
                CheckCode = AuditCheckCode.MATH,
                Status = AuditCheckStatus.PASS,
                Message = "soft delete probe"
            };

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                invoice.AuditChecks.Add(check);
                db.Invoices.Add(invoice);
                await db.SaveChangesAsync();

                db.AuditChecks.Remove(check);
                await db.SaveChangesAsync();
            }

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                (await db.AuditChecks.AnyAsync(c => c.Id == check.Id)).Should().BeFalse();

                var persisted = await db.AuditChecks.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == check.Id);
                persisted.Deleted.Should().BeTrue();
                persisted.UpdatedDate.Should().NotBeNull();
                persisted.Message.Should().Be("soft delete probe");

                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_checks WHERE invoice_id = {invoice.Id}");
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoices WHERE id = {invoice.Id}");
            }
        }
        finally
        {
            await PurgeCompanyAsync(fixture);
        }
    }

    [IntegrationFact]
    public async Task Saving_A_Child_Row_Without_An_Existing_Active_Parent_Should_Be_Rejected()
    {
        using var client = _factory.CreateClient();
        var fixture = await CreateCompanyWithAdminAsync();
        var deletedInvoice = BuildInvoice(fixture.CompanyId);
        deletedInvoice.Deleted = true;
        deletedInvoice.DeletedReason = "orphan probe";

        try
        {
            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.Invoices.Add(deletedInvoice);
                await db.SaveChangesAsync();
            }

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var missingParentId = Guid.NewGuid();
                db.AuditChecks.Add(new AuditCheck
                {
                    InvoiceId = missingParentId,
                    CheckCode = AuditCheckCode.SIGNATURE,
                    Status = AuditCheckStatus.PASS,
                    Message = "orphan probe"
                });

                var missingParent = async () => await db.SaveChangesAsync();
                (await missingParent.Should().ThrowAsync<ReferentialIntegrityException>())
                    .Which.PrincipalEntity.Should().Be(nameof(Invoice));
            }

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.InvoiceItems.Add(new InvoiceItem
                {
                    InvoiceId = deletedInvoice.Id,
                    LineNo = 1,
                    ItemName = "orphan probe"
                });

                var softDeletedParent = async () => await db.SaveChangesAsync();
                await softDeletedParent.Should().ThrowAsync<ReferentialIntegrityException>();
            }

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                (await db.AuditChecks.IgnoreQueryFilters().AnyAsync(c => c.Message == "orphan probe")).Should().BeFalse();
                (await db.InvoiceItems.IgnoreQueryFilters().AnyAsync(i => i.InvoiceId == deletedInvoice.Id)).Should().BeFalse();
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoices WHERE id = {deletedInvoice.Id}");
            }
        }
        finally
        {
            await PurgeCompanyAsync(fixture);
        }
    }

    [IntegrationFact]
    public async Task Updating_Company_And_User_Should_Stamp_Updated_Columns_From_Jwt_Subject()
    {
        using var client = _factory.CreateClient();
        var fixture = await CreateCompanyWithAdminAsync();

        try
        {
            var token = await LoginAsync(client, fixture.Email);

            var updateCompany = new HttpRequestMessage(HttpMethod.Put, "/api/v1/admin/company")
            {
                Content = JsonContent.Create(new UpdateCompanyRequest(
                    Name: "Audit Column Probe Company",
                    TaxCode: "0312345678",
                    LegacyTaxCode: null,
                    Address: "Updated by audit column test",
                    Settings: new CompanySettingsDto(1m, 15m, new[] { 30, 14, 7 }, MaskSensitiveFieldsForOwner: false)))
            };
            updateCompany.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            (await client.SendAsync(updateCompany)).StatusCode.Should().Be(HttpStatusCode.OK);

            var updateUser = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/admin/users/{fixture.UserId}")
            {
                Content = JsonContent.Create(new UpdateUserRequest("Audit Column Probe Admin", null, null, null))
            };
            updateUser.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            (await client.SendAsync(updateUser)).StatusCode.Should().Be(HttpStatusCode.OK);

            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var company = await db.Companies.AsNoTracking().SingleAsync(c => c.Id == fixture.CompanyId);
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == fixture.UserId);

            company.UpdatedUser.Should().Be(fixture.UserId);
            company.UpdatedDate.Should().NotBeNull();
            company.UpdatedDate!.Value.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2));
            company.CreatedUser.Should().BeNull();
            company.CreatedDate.Should().BeBefore(company.UpdatedDate.Value);

            user.UpdatedUser.Should().Be(fixture.UserId);
            user.UpdatedDate.Should().NotBeNull();
            user.FullName.Should().Be("Audit Column Probe Admin");
        }
        finally
        {
            await PurgeCompanyAsync(fixture);
        }
    }

    private static Invoice BuildInvoice(Guid companyId) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        Direction = InvoiceDirection.INPUT,
        TemplateCode = "1",
        SerialCode = "C26PRB",
        InvoiceNumber = $"P{Random.Shared.Next(100000, 999999)}",
        IssueDate = new DateOnly(2026, 11, 20),
        SellerTaxCode = "0312345678",
        SellerName = "Persistence Probe Seller",
        TotalAmount = 1000m,
        AuditStatus = AuditStatus.VERIFIED
    };

    private async Task<TestTenant> CreateCompanyWithAdminAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();

        var company = new Company
        {
            Id = Guid.NewGuid(),
            Name = "Persistence Probe Company",
            TaxCode = "0312345678"
        };
        var user = new User
        {
            Id = Guid.NewGuid(),
            CompanyId = company.Id,
            Email = $"persistence-{Guid.NewGuid():N}@local.test",
            PasswordHash = hasher.Hash(TestPassword),
            FullName = "Persistence Probe Admin",
            Role = UserRole.ADMIN,
            IsActive = true
        };

        db.Companies.Add(company);
        db.Users.Add(user);
        await db.SaveChangesAsync();

        return new TestTenant(company.Id, user.Id, user.Email);
    }

    private async Task PurgeCompanyAsync(TestTenant tenant)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_logs WHERE company_id = {tenant.CompanyId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM revoked_refresh_tokens WHERE user_id = {tenant.UserId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE id = {tenant.UserId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM companies WHERE id = {tenant.CompanyId}");
    }

    private static async Task<string> LoginAsync(HttpClient client, string email)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, TestPassword));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<LoginResponse>();
        return body!.AccessToken;
    }

    private sealed record TestTenant(Guid CompanyId, Guid UserId, string Email);
}
