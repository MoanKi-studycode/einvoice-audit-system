using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class LookupCodeCollisionIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string SharedDlhdonId = "HDon1";
    private const string Password = "TestPass@123";
    private const string SupplierATaxCode = "0109999999";
    private const string SupplierBTaxCode = "0108888888";

    private readonly ApiWebApplicationFactory _factory;

    public LookupCodeCollisionIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Two_Suppliers_Sharing_DlhdonId_Should_Both_Be_Created_Across_Directions()
    {
        await using var tenant = await IsolatedTenant.CreateAsync(_factory, SupplierATaxCode, SupplierBTaxCode);
        using var client = _factory.CreateClient();
        var token = await LoginAsync(client, tenant.Email);

        var supplierA = CreateInvoiceXml(SupplierATaxCode, "CÔNG TY NHÀ CUNG CẤP A", "C26TQA", "07361300");
        var supplierB = CreateInvoiceXml(SupplierBTaxCode, "CÔNG TY NHÀ CUNG CẤP B", "C26TQA", "07361300");

        var first = await UploadSingleAsync(client, token, "INPUT", "supplier-a.xml", supplierA);
        var second = await UploadSingleAsync(client, token, "OUTPUT", "supplier-b.xml", supplierB);

        first.Processed.Should().ContainSingle();
        second.Processed.Should().ContainSingle();
        second.Rejected.Should().BeEmpty();
        second.Processed[0].InvoiceId.Should().NotBe(first.Processed[0].InvoiceId);

        var invoices = await tenant.LoadInvoicesAsync();
        invoices.Should().HaveCount(2);
        invoices.Should().OnlyContain(i => i.LookupCode == SharedDlhdonId);
        invoices.Single(i => i.SellerTaxCode == SupplierATaxCode).Direction.Should().Be(InvoiceDirection.INPUT);
        invoices.Single(i => i.SellerTaxCode == SupplierBTaxCode).Direction.Should().Be(InvoiceDirection.OUTPUT);
    }

    [IntegrationFact]
    public async Task Same_Supplier_Reusing_DlhdonId_For_Another_Invoice_Should_Create_It_And_Exact_Reupload_Should_Be_Skipped()
    {
        await using var tenant = await IsolatedTenant.CreateAsync(_factory, SupplierATaxCode);
        using var client = _factory.CreateClient();
        var token = await LoginAsync(client, tenant.Email);

        var invoice1300 = CreateInvoiceXml(SupplierATaxCode, "CÔNG TY NHÀ CUNG CẤP A", "C26TQA", "07361300");
        var invoice1301 = CreateInvoiceXml(SupplierATaxCode, "CÔNG TY NHÀ CUNG CẤP A", "C26TQA", "07361301");

        var first = await UploadSingleAsync(client, token, "INPUT", "07361300.xml", invoice1300);
        var second = await UploadSingleAsync(client, token, "INPUT", "07361301.xml", invoice1301);
        var reupload = await UploadSingleAsync(client, token, "INPUT", "07361300-again.xml", invoice1300);

        first.Processed.Should().ContainSingle();
        second.Processed.Should().ContainSingle();
        second.Processed[0].InvoiceId.Should().NotBe(first.Processed[0].InvoiceId);
        reupload.Processed.Should().BeEmpty();
        reupload.SkippedDuplicates.Should().ContainSingle()
            .Which.InvoiceId.Should().Be(first.Processed[0].InvoiceId);

        var invoices = await tenant.LoadInvoicesAsync();
        invoices.Select(i => i.InvoiceNumber).Should().BeEquivalentTo(new[] { "07361300", "07361301" });
    }

    [IntegrationFact]
    public async Task Partial_Unique_Index_Should_Scope_Keys_By_Seller_And_Ignore_Deleted_Rows()
    {
        await using var tenant = await IsolatedTenant.CreateAsync(_factory);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var definition = await db.Database
                .SqlQueryRaw<string>(
                    "SELECT indexdef AS \"Value\" FROM pg_indexes WHERE tablename = 'invoices' AND indexname = 'ux_invoices_unique_active'")
                .SingleAsync();
            definition.Should().Contain("UNIQUE")
                .And.Contain("company_id, seller_tax_code, template_code, serial_code, invoice_number")
                .And.Contain("WHERE (deleted = false)");

            var foreignKeys = await db.Database
                .SqlQueryRaw<int>(
                    "SELECT count(*)::int AS \"Value\" FROM pg_constraint WHERE contype = 'f' AND conrelid = 'invoices'::regclass AND pg_get_constraintdef(oid) LIKE '%lookup_code%'")
                .SingleAsync();
            foreignKeys.Should().Be(0);

            db.Invoices.Add(tenant.NewInvoice(SupplierATaxCode));
            db.Invoices.Add(tenant.NewInvoice(SupplierBTaxCode));
            await db.SaveChangesAsync();
        }

        var invoices = await tenant.LoadInvoicesAsync();
        invoices.Should().HaveCount(2);
        invoices.Select(i => i.SellerTaxCode).Should().BeEquivalentTo(new[] { SupplierATaxCode, SupplierBTaxCode });
    }

    private static byte[] CreateInvoiceXml(string sellerTaxCode, string sellerName, string serialCode, string invoiceNumber) =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: sellerTaxCode,
            sellerName: sellerName,
            certTaxCode: sellerTaxCode,
            certCommonName: sellerName,
            templateCode: "1",
            serialCode: serialCode,
            invoiceNumber: invoiceNumber,
            mccqt: null,
            issuer: TestPki.SharedRoot,
            dlhdonId: SharedDlhdonId).XmlBytes;

    private static async Task<string> LoginAsync(HttpClient client, string email)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, Password));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<LoginResponse>();
        return dto!.AccessToken;
    }

    private static async Task<BatchUploadResponse> UploadSingleAsync(
        HttpClient client,
        string token,
        string direction,
        string fileName,
        byte[] content)
    {
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(direction), "direction");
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

    private sealed class IsolatedTenant : IAsyncDisposable
    {
        private readonly ApiWebApplicationFactory _factory;
        private readonly List<string> _seededCacheTaxCodes = new();

        private IsolatedTenant(ApiWebApplicationFactory factory, Guid companyId, Guid userId, string email)
        {
            _factory = factory;
            CompanyId = companyId;
            UserId = userId;
            Email = email;
        }

        public Guid CompanyId { get; }
        public Guid UserId { get; }
        public string Email { get; }

        public static async Task<IsolatedTenant> CreateAsync(ApiWebApplicationFactory factory, params string[] partnerTaxCodes)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();

            var company = new Company
            {
                Id = Guid.NewGuid(),
                Name = "Lookup Collision Test Company",
                TaxCode = "0107777777"
            };
            var user = new User
            {
                Id = Guid.NewGuid(),
                CompanyId = company.Id,
                Email = $"lookup-collision-{Guid.NewGuid():N}@local.test",
                PasswordHash = hasher.Hash(Password),
                FullName = "Lookup Collision Admin",
                Role = UserRole.ADMIN,
                IsActive = true
            };
            db.Companies.Add(company);
            db.Users.Add(user);
            await db.SaveChangesAsync();

            var tenant = new IsolatedTenant(factory, company.Id, user.Id, user.Email);
            foreach (var taxCode in partnerTaxCodes)
            {
                var cached = await db.PartnerTaxCaches.IgnoreQueryFilters().AnyAsync(p => p.TaxCode == taxCode);
                if (cached)
                {
                    continue;
                }

                db.PartnerTaxCaches.Add(new PartnerTaxCache
                {
                    TaxCode = taxCode,
                    LegalName = $"NHÀ CUNG CẤP {taxCode}",
                    Address = "Hà Nội",
                    RawResponseJson = "{}",
                    FetchedAt = DateTimeOffset.UtcNow
                });
                tenant._seededCacheTaxCodes.Add(taxCode);
            }

            await db.SaveChangesAsync();
            return tenant;
        }

        public Invoice NewInvoice(string sellerTaxCode) => new()
        {
            Id = Guid.NewGuid(),
            CompanyId = CompanyId,
            Direction = InvoiceDirection.INPUT,
            TemplateCode = "1",
            SerialCode = "C26TQA",
            InvoiceNumber = "07361300",
            IssueDate = new DateOnly(2026, 11, 25),
            LookupCode = SharedDlhdonId,
            SellerTaxCode = sellerTaxCode,
            SellerName = $"NHÀ CUNG CẤP {sellerTaxCode}",
            TotalAmount = 300000m,
            LifecycleStatus = LifecycleStatus.ORIGINAL,
            AuditStatus = AuditStatus.PENDING_XML,
            CreatedDate = DateTimeOffset.UtcNow
        };

        public async Task<List<Invoice>> LoadInvoicesAsync()
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return await db.Invoices.AsNoTracking()
                .Where(i => i.CompanyId == CompanyId && !i.Deleted)
                .ToListAsync();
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
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_checks WHERE invoice_id = ANY({invoiceIds.ToArray()})");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoice_items WHERE invoice_id = ANY({invoiceIds.ToArray()})");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoice_files WHERE invoice_id = ANY({invoiceIds.ToArray()})");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoices WHERE company_id = {CompanyId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_logs WHERE company_id = {CompanyId} OR user_id = {UserId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM revoked_refresh_tokens WHERE user_id = {UserId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE id = {UserId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM partner_tax_cache WHERE tax_code = ANY({cacheTaxCodes}) AND tax_code <> {ApiWebApplicationFactory.SharedSellerTaxCode}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM companies WHERE id = {CompanyId}");
        }
    }
}
