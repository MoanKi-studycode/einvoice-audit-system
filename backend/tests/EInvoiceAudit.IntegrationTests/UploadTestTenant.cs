using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

internal sealed class UploadTestTenant : IAsyncDisposable
{
    public const string Password = "TestPass@123";

    private readonly ApiWebApplicationFactory _factory;
    private readonly List<string> _seededCacheTaxCodes = new();

    private UploadTestTenant(ApiWebApplicationFactory factory, Guid companyId, Guid userId, string email)
    {
        _factory = factory;
        CompanyId = companyId;
        UserId = userId;
        Email = email;
    }

    public Guid CompanyId { get; }
    public Guid UserId { get; }
    public string Email { get; }

    public static async Task<UploadTestTenant> CreateAsync(
        ApiWebApplicationFactory factory,
        string label,
        params (string TaxCode, string LegalName)[] partners)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();

        var company = new Company
        {
            Id = Guid.NewGuid(),
            Name = $"{label} Test Company",
            TaxCode = "0105555555"
        };
        var user = new User
        {
            Id = Guid.NewGuid(),
            CompanyId = company.Id,
            Email = $"{label.ToLowerInvariant().Replace(' ', '-')}-{Guid.NewGuid():N}@local.test",
            PasswordHash = hasher.Hash(Password),
            FullName = $"{label} Accountant",
            Role = UserRole.ACCOUNTANT,
            IsActive = true
        };
        db.Companies.Add(company);
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var tenant = new UploadTestTenant(factory, company.Id, user.Id, user.Email);
        foreach (var (taxCode, legalName) in partners)
        {
            if (await db.PartnerTaxCaches.IgnoreQueryFilters().AnyAsync(p => p.TaxCode == taxCode))
            {
                continue;
            }

            db.PartnerTaxCaches.Add(new PartnerTaxCache
            {
                TaxCode = taxCode,
                LegalName = legalName,
                Address = "Hà Nội",
                RawResponseJson = "{}",
                FetchedAt = DateTimeOffset.UtcNow
            });
            tenant._seededCacheTaxCodes.Add(taxCode);
        }

        await db.SaveChangesAsync();
        return tenant;
    }

    public async Task<(Guid Id, string Email)> AddUserAsync(UserRole role)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var user = new User
        {
            Id = Guid.NewGuid(),
            CompanyId = CompanyId,
            Email = $"{role.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}@local.test",
            PasswordHash = hasher.Hash(Password),
            FullName = $"Test {role}",
            Role = role,
            IsActive = true
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return (user.Id, user.Email);
    }

    public async Task SetMaskSensitiveFieldsForOwnerAsync(bool enabled)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var company = await db.Companies.SingleAsync(c => c.Id == CompanyId);
        company.SettingsJson = (CompanySettings.Parse(company.SettingsJson) with { MaskSensitiveFieldsForOwner = enabled }).ToJson();
        await db.SaveChangesAsync();
    }

    public async Task<int> CountAuditLogsAsync(Guid userId, string action)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditLogs.AsNoTracking()
            .CountAsync(a => a.CompanyId == CompanyId && a.UserId == userId && a.Action == action);
    }

    public async Task<List<InvoiceFile>> LoadFilesAsync(Guid invoiceId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.InvoiceFiles.AsNoTracking()
            .Where(f => f.InvoiceId == invoiceId)
            .ToListAsync();
    }

    public Task<string> LoginAsync(HttpClient client) => LoginAsync(client, Email);

    public static async Task<string> LoginAsync(HttpClient client, string email)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, Password));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<LoginResponse>();
        return dto!.AccessToken;
    }

    public static async Task<BatchUploadResponse> UploadXmlAsync(HttpClient client, string token, string fileName, byte[] content)
    {
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent("INPUT"), "direction");
        var part = new ByteArrayContent(content);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        multipart.Add(part, "files", fileName);

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/invoices/upload") { Content = multipart };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await client.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        resp.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return (await resp.Content.ReadFromJsonAsync<BatchUploadResponse>())!;
    }

    public static Dictionary<string, string?> ReadDetails(AuditCheck check)
    {
        check.DetailsJson.Should().NotBeNullOrWhiteSpace();
        using var document = JsonDocument.Parse(check.DetailsJson!);
        return document.RootElement.EnumerateObject()
            .ToDictionary(
                p => p.Name,
                p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText());
    }

    public async Task<Invoice> LoadInvoiceAsync(Guid invoiceId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Invoices.AsNoTracking()
            .SingleAsync(i => i.Id == invoiceId && i.CompanyId == CompanyId);
    }

    public async Task<AuditCheck> LoadLatestCheckAsync(Guid invoiceId, AuditCheckCode checkCode)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditChecks.AsNoTracking()
            .Where(c => c.InvoiceId == invoiceId && c.CheckCode == checkCode)
            .OrderByDescending(c => c.RunNo)
            .FirstAsync();
    }

    public async ValueTask DisposeAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var invoiceIds = await db.Invoices.IgnoreQueryFilters()
            .Where(i => i.CompanyId == CompanyId)
            .Select(i => i.Id)
            .ToListAsync();
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        var objectKeys = await db.InvoiceFiles.IgnoreQueryFilters()
            .Where(f => invoiceIds.Contains(f.InvoiceId))
            .Select(f => f.ObjectKey)
            .ToListAsync();
        foreach (var objectKey in objectKeys)
        {
            await storage.DeleteIfExistsAsync(objectKey);
        }

        var cacheTaxCodes = _seededCacheTaxCodes.ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoice_payment_confirmations WHERE company_id = {CompanyId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM email_sync_messages WHERE company_id = {CompanyId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM email_sync_logs WHERE company_id = {CompanyId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM email_sync_configs WHERE company_id = {CompanyId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_checks WHERE invoice_id = ANY({invoiceIds.ToArray()})");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoice_items WHERE invoice_id = ANY({invoiceIds.ToArray()})");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoice_files WHERE invoice_id = ANY({invoiceIds.ToArray()})");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoices WHERE company_id = {CompanyId}");
        var userIds = await db.Users.IgnoreQueryFilters()
            .Where(u => u.CompanyId == CompanyId)
            .Select(u => u.Id)
            .ToArrayAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_logs WHERE company_id = {CompanyId} OR user_id = ANY({userIds})");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM revoked_refresh_tokens WHERE user_id = ANY({userIds})");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE company_id = {CompanyId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM partner_tax_cache WHERE tax_code = ANY({cacheTaxCodes}) AND tax_code <> {ApiWebApplicationFactory.SharedSellerTaxCode}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM companies WHERE id = {CompanyId}");
    }
}
