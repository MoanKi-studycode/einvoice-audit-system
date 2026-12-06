using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class InvoiceRestoreIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private readonly ApiWebApplicationFactory _factory;

    public InvoiceRestoreIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Admin_Can_List_SoftDeleted_And_Restore_Invoice_With_AuditLog_While_NonAdmin_Gets_403_And_Duplicate_Key_Gets_409()
    {
        using var client = _factory.CreateClient();
        var createdInvoiceIds = new List<Guid>();
        Guid accountantUserId = Guid.Empty;
        var accountantEmail = $"acct-restore-{Guid.NewGuid():N}@local.test";
        var tag = Random.Shared.Next(10000, 99999);
        var invoiceNumber = $"RST{tag}";

        try
        {
            Guid firstInvoiceId;
            Guid secondConflictInvoiceId;

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
                var admin = await db.Users.FirstAsync(u => u.Email.ToLower() == "admin@local.test");

                var accountant = new User
                {
                    CompanyId = admin.CompanyId,
                    Email = accountantEmail,
                    PasswordHash = hasher.Hash("Secret@123"),
                    FullName = "Restore Test Accountant",
                    Role = UserRole.ACCOUNTANT,
                    IsActive = true
                };
                db.Users.Add(accountant);

                var deletedInvoice = new Invoice
                {
                    CompanyId = admin.CompanyId,
                    Direction = InvoiceDirection.INPUT,
                    TemplateCode = "1",
                    SerialCode = "C26RST",
                    InvoiceNumber = invoiceNumber,
                    IssueDate = new DateOnly(2026, 11, 20),
                    SellerTaxCode = "0312345678",
                    SellerName = "Restore Test Vendor",
                    TotalBeforeTax = 500000m,
                    TotalVat = 50000m,
                    TotalAmount = 550000m,
                    LifecycleStatus = LifecycleStatus.ORIGINAL,
                    AuditStatus = AuditStatus.VERIFIED,
                    IsDeleted = true,
                    DeletedReason = "Kế toán xóa nhầm kỳ",
                    DeletedBy = admin.Id,
                    DeletedAt = DateTimeOffset.UtcNow.AddMinutes(-15)
                };

                var secondDeletedDuplicate = new Invoice
                {
                    CompanyId = admin.CompanyId,
                    Direction = InvoiceDirection.INPUT,
                    TemplateCode = "1",
                    SerialCode = "C26RST",
                    InvoiceNumber = invoiceNumber,
                    IssueDate = new DateOnly(2026, 11, 20),
                    SellerTaxCode = "0312345678",
                    SellerName = "Restore Test Vendor",
                    TotalBeforeTax = 500000m,
                    TotalVat = 50000m,
                    TotalAmount = 550000m,
                    LifecycleStatus = LifecycleStatus.ORIGINAL,
                    AuditStatus = AuditStatus.VERIFIED,
                    IsDeleted = true,
                    DeletedReason = "Bản trùng bị xóa",
                    DeletedBy = admin.Id,
                    DeletedAt = DateTimeOffset.UtcNow.AddMinutes(-10)
                };

                db.Invoices.AddRange(deletedInvoice, secondDeletedDuplicate);
                await db.SaveChangesAsync();

                accountantUserId = accountant.Id;
                firstInvoiceId = deletedInvoice.Id;
                secondConflictInvoiceId = secondDeletedDuplicate.Id;
                createdInvoiceIds.AddRange(new[] { firstInvoiceId, secondConflictInvoiceId });
            }

            var adminToken = await LoginAsync(client, "admin@local.test", "ChangeMe@123");
            var accountantToken = await LoginAsync(client, accountantEmail, "Secret@123");

            // 1. Non-Admin requesting includeDeleted=true -> 403 Forbidden
            var acctListResp = await SendAsync(client, HttpMethod.Get, $"/api/v1/invoices?includeDeleted=true&search={invoiceNumber}", accountantToken);
            acctListResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            acctListResp.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

            // 2. Non-Admin attempting restore -> 403 Forbidden
            var acctRestoreResp = await SendAsync(client, HttpMethod.Post, $"/api/v1/invoices/{firstInvoiceId}/restore", accountantToken);
            acctRestoreResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            acctRestoreResp.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

            // 3. Admin listing with includeDeleted=true returns deleted records with DeletedReason and excludes them from TotalAmountSum
            var adminListResp = await SendAsync(client, HttpMethod.Get, $"/api/v1/invoices?includeDeleted=true&search={invoiceNumber}", adminToken);
            adminListResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var adminList = await adminListResp.Content.ReadFromJsonAsync<InvoiceListResponse>();
            adminList.Should().NotBeNull();
            adminList!.TotalCount.Should().Be(2);
            adminList.TotalAmountSum.Should().Be(0m);
            adminList.Items.Should().Contain(i =>
                i.Id == firstInvoiceId &&
                i.IsDeleted &&
                i.DeletedReason == "Kế toán xóa nhầm kỳ" &&
                i.DeletedAt != null);

            // 4. Admin restores firstInvoiceId -> 200 OK, clears deletion fields, writes RESTORE audit log
            var restoreResp = await SendAsync(client, HttpMethod.Post, $"/api/v1/invoices/{firstInvoiceId}/restore", adminToken);
            restoreResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var restoreDto = await restoreResp.Content.ReadFromJsonAsync<RestoreInvoiceResponse>();
            restoreDto.Should().NotBeNull();
            restoreDto!.Id.Should().Be(firstInvoiceId);
            restoreDto.IsDeleted.Should().BeFalse();

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var restored = await db.Invoices.AsNoTracking().FirstAsync(i => i.Id == firstInvoiceId);
                restored.IsDeleted.Should().BeFalse();
                restored.DeletedReason.Should().BeNull();
                restored.DeletedBy.Should().BeNull();
                restored.DeletedAt.Should().BeNull();

                var hasRestoreLog = await db.AuditLogs.AsNoTracking().AnyAsync(a =>
                    a.Action == "RESTORE" &&
                    a.EntityType == "Invoice" &&
                    a.EntityId == firstInvoiceId.ToString());
                hasRestoreLog.Should().BeTrue();
            }

            // 5. Restoring secondDeletedDuplicate with the exact same invoice key as the now-active invoice -> 409 Conflict
            var conflictResp = await SendAsync(client, HttpMethod.Post, $"/api/v1/invoices/{secondConflictInvoiceId}/restore", adminToken);
            conflictResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
            conflictResp.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
            var conflictDoc = JsonDocument.Parse(await conflictResp.Content.ReadAsStringAsync());
            conflictDoc.RootElement.GetProperty("errorCode").GetString().Should().Be("DUPLICATE_INVOICE");

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var stillDeleted = await db.Invoices.AsNoTracking().FirstAsync(i => i.Id == secondConflictInvoiceId);
                stillDeleted.IsDeleted.Should().BeTrue();
            }
        }
        finally
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var idStrings = createdInvoiceIds.Select(id => id.ToString()).ToArray();
            var logs = await db.AuditLogs
                .Where(a => a.UserId == accountantUserId || (a.EntityId != null && idStrings.Contains(a.EntityId)))
                .ToListAsync();
            db.AuditLogs.RemoveRange(logs);

            var invoices = await db.Invoices
                .Where(i => createdInvoiceIds.Contains(i.Id))
                .ToListAsync();
            db.Invoices.RemoveRange(invoices);

            if (accountantUserId != Guid.Empty)
            {
                var users = await db.Users.Where(u => u.Id == accountantUserId).ToListAsync();
                db.Users.RemoveRange(users);
            }

            await db.SaveChangesAsync();
        }
    }

    private static async Task<string> LoginAsync(HttpClient client, string email, string password)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<LoginResponse>();
        return dto!.AccessToken;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string token)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(req);
    }
}
