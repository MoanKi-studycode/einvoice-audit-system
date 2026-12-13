using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class CashRegisterClassificationIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string Password = "TestPass@123";
    private const string SellerTaxCode = "0106666666";
    private const string SellerName = "CÔNG TY BÁN LẺ MÁY TÍNH TIỀN";

    private readonly ApiWebApplicationFactory _factory;

    public CashRegisterClassificationIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Coded_Sales_Invoice_Template_2_Without_Cqt_Signature_Should_Be_Stored_As_Invalid_Not_Cash_Register()
    {
        await using var tenant = await IsolatedTenant.CreateAsync(_factory, SellerTaxCode);
        using var client = _factory.CreateClient();
        var token = await LoginAsync(client, tenant.Email);

        var xml = CreateInvoiceXml("2", "C26TAA", "00000101", mccqt: null);
        var response = await UploadSingleAsync(client, token, "2C26TAA_00000101.xml", xml);

        response.Processed.Should().ContainSingle();
        var invoiceId = response.Processed[0].InvoiceId;
        var invoice = await tenant.LoadInvoiceAsync(invoiceId);
        invoice.TemplateCode.Should().Be("2");
        invoice.SerialCode.Should().Be("C26TAA");
        invoice.AuditStatus.Should().Be(AuditStatus.INVALID);

        var signature = await tenant.LoadLatestCheckAsync(invoiceId, AuditCheckCode.SIGNATURE);
        signature.Status.Should().Be(AuditCheckStatus.FAIL);
        var details = ReadDetails(signature);
        details["isCashRegister"].Should().Be("false");
        details["cqtSignature"].Should().Be("NOT_PRESENT");
        details["errorCode"].Should().Be(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
    }

    [IntegrationFact]
    public async Task Vat_Cash_Register_Invoice_Template_1_With_M1_Mccqt_Should_Pass_Signature_Without_False_Cqt_Warning()
    {
        await using var tenant = await IsolatedTenant.CreateAsync(_factory, SellerTaxCode);
        using var client = _factory.CreateClient();
        var token = await LoginAsync(client, tenant.Email);

        var xml = CreateInvoiceXml("1", "C26MAA", "00000202", mccqt: "M1-26-76AH1-00003000202");
        var response = await UploadSingleAsync(client, token, "1C26MAA_00000202.xml", xml);

        response.Processed.Should().ContainSingle();
        var invoiceId = response.Processed[0].InvoiceId;
        var invoice = await tenant.LoadInvoiceAsync(invoiceId);
        invoice.TemplateCode.Should().Be("1");
        invoice.SerialCode.Should().Be("C26MAA");
        invoice.AuditStatus.Should().NotBe(AuditStatus.INVALID);

        var signature = await tenant.LoadLatestCheckAsync(invoiceId, AuditCheckCode.SIGNATURE);
        signature.Status.Should().Be(AuditCheckStatus.PASS);
        var details = ReadDetails(signature);
        details["isCashRegister"].Should().Be("true");
        details["cqtSignature"].Should().Be("NOT_REQUIRED_CASH_REGISTER");
        details.Should().NotContainKey("errorCode");
        signature.DetailsJson.Should().NotContain(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
    }

    private static byte[] CreateInvoiceXml(string templateCode, string serialCode, string invoiceNumber, string? mccqt) =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: SellerTaxCode,
            certCommonName: SellerName,
            templateCode: templateCode,
            serialCode: serialCode,
            invoiceNumber: invoiceNumber,
            mccqt: mccqt,
            includeCqtSignature: false,
            issuer: TestPki.SharedRoot,
            dlhdonId: $"CR{templateCode}{serialCode}{invoiceNumber}").XmlBytes;

    private static Dictionary<string, string?> ReadDetails(AuditCheck check)
    {
        check.DetailsJson.Should().NotBeNullOrWhiteSpace();
        using var document = JsonDocument.Parse(check.DetailsJson!);
        return document.RootElement.EnumerateObject()
            .ToDictionary(
                p => p.Name,
                p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText());
    }

    private static async Task<string> LoginAsync(HttpClient client, string email)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, Password));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<LoginResponse>();
        return dto!.AccessToken;
    }

    private static async Task<BatchUploadResponse> UploadSingleAsync(HttpClient client, string token, string fileName, byte[] content)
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
                Name = "Cash Register Classification Test Company",
                TaxCode = "0105555555"
            };
            var user = new User
            {
                Id = Guid.NewGuid(),
                CompanyId = company.Id,
                Email = $"cash-register-{Guid.NewGuid():N}@local.test",
                PasswordHash = hasher.Hash(Password),
                FullName = "Cash Register Accountant",
                Role = UserRole.ACCOUNTANT,
                IsActive = true
            };
            db.Companies.Add(company);
            db.Users.Add(user);
            await db.SaveChangesAsync();

            var tenant = new IsolatedTenant(factory, company.Id, user.Id, user.Email);
            foreach (var taxCode in partnerTaxCodes)
            {
                if (await db.PartnerTaxCaches.IgnoreQueryFilters().AnyAsync(p => p.TaxCode == taxCode))
                {
                    continue;
                }

                db.PartnerTaxCaches.Add(new PartnerTaxCache
                {
                    TaxCode = taxCode,
                    LegalName = SellerName,
                    Address = "Hà Nội",
                    RawResponseJson = "{}",
                    FetchedAt = DateTimeOffset.UtcNow
                });
                tenant._seededCacheTaxCodes.Add(taxCode);
            }

            await db.SaveChangesAsync();
            return tenant;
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
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_checks WHERE invoice_id = ANY({invoiceIds.ToArray()})");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoice_items WHERE invoice_id = ANY({invoiceIds.ToArray()})");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoice_files WHERE invoice_id = ANY({invoiceIds.ToArray()})");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invoices WHERE company_id = {CompanyId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_logs WHERE company_id = {CompanyId} OR user_id = {UserId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM revoked_refresh_tokens WHERE user_id = {UserId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE id = {UserId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM partner_tax_cache WHERE tax_code = ANY({cacheTaxCodes})");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM companies WHERE id = {CompanyId}");
        }
    }
}
