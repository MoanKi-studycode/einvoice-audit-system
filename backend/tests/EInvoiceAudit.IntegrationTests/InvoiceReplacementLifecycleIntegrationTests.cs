using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class InvoiceReplacementLifecycleIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string SellerTaxCode = "0312345999";
    private const string SellerName = "CÔNG TY TNHH BÁN HÀNG MẪU";
    private const string OriginalNumber = "00000101";
    private const string ReplacementNumber = "00000102";
    private const decimal OriginalAmount = 300000m;
    private const decimal ReplacementAmount = 450000m;

    private readonly ApiWebApplicationFactory _factory;

    public InvoiceReplacementLifecycleIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Invalid_Replacement_Should_Not_Replace_The_Original_Or_Remove_It_From_Totals()
    {
        await using var tenant = await CreateTenantAsync();
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);

        var originalId = await UploadAsync(client, token, "original.xml", OriginalXml());
        var forgedId = await UploadAsync(client, token, "forged.xml", Tamper(ReplacementXml()));

        (await tenant.LoadInvoiceAsync(forgedId)).AuditStatus.Should().Be(AuditStatus.INVALID);
        (await tenant.LoadInvoiceAsync(originalId)).LifecycleStatus.Should().Be(LifecycleStatus.ORIGINAL);
        (await SumAsync(client, token, OriginalNumber)).Should().Be(OriginalAmount);
    }

    [IntegrationFact]
    public async Task Deleting_A_Replacement_Should_Revert_The_Original_And_Restoring_Should_Replace_It_Again()
    {
        await using var tenant = await CreateTenantAsync();
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);

        var originalId = await UploadAsync(client, token, "original.xml", OriginalXml());
        var replacementId = await UploadAsync(client, token, "replacement.xml", ReplacementXml());

        (await tenant.LoadInvoiceAsync(replacementId)).AuditStatus.Should().NotBe(AuditStatus.INVALID);
        (await tenant.LoadInvoiceAsync(originalId)).LifecycleStatus.Should().Be(LifecycleStatus.REPLACED);

        using var deleted = await SendAsync(client, HttpMethod.Delete, $"/api/v1/invoices/{replacementId}", token, new SoftDeleteInvoiceRequest("Tải nhầm tờ thay thế"));
        deleted.StatusCode.Should().Be(HttpStatusCode.OK);
        (await tenant.LoadInvoiceAsync(originalId)).LifecycleStatus.Should().Be(LifecycleStatus.ORIGINAL);

        var (_, adminEmail) = await tenant.AddUserAsync(UserRole.ADMIN);
        var adminToken = await UploadTestTenant.LoginAsync(client, adminEmail);
        using var restored = await SendAsync(client, HttpMethod.Post, $"/api/v1/invoices/{replacementId}/restore", adminToken);
        restored.StatusCode.Should().Be(HttpStatusCode.OK);
        (await tenant.LoadInvoiceAsync(originalId)).LifecycleStatus.Should().Be(LifecycleStatus.REPLACED);
    }

    [IntegrationFact]
    public async Task Replacement_Turned_Invalid_By_Its_Pdf_Should_Revert_The_Original()
    {
        await using var tenant = await CreateTenantAsync();
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);

        var originalId = await UploadAsync(client, token, "original.xml", OriginalXml());
        var replacementId = await UploadAsync(client, token, "replacement.xml", ReplacementXml());
        (await tenant.LoadInvoiceAsync(originalId)).LifecycleStatus.Should().Be(LifecycleStatus.REPLACED);

        var tamperedPdf = InvoicePdfFactory.CreateTextPdf(new[]
        {
            SellerName,
            $"Mã số thuế: {SellerTaxCode}",
            "Ngày 26 tháng 11 năm 2026",
            "Ký hiệu: 2C26MRL",
            $"Số: {ReplacementNumber}",
            "Cộng tiền bán hàng hóa, dịch vụ: 999.000",
            $"Mã tra cứu: LIFECYCLE{ReplacementNumber}"
        });
        (await UploadAsync(client, token, "replacement.pdf", tamperedPdf)).Should().Be(replacementId);

        (await tenant.LoadInvoiceAsync(replacementId)).AuditStatus.Should().Be(AuditStatus.INVALID);
        (await tenant.LoadInvoiceAsync(originalId)).LifecycleStatus.Should().Be(LifecycleStatus.ORIGINAL);
    }

    [IntegrationTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Zip_Order_Should_Not_Change_The_Lifecycle_Of_A_Replaced_Invoice(bool replacementFirst)
    {
        await using var tenant = await CreateTenantAsync();
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);

        var entries = new[] { ("00000101.xml", OriginalXml()), ("00000102.xml", ReplacementXml()) };
        var response = await UploadTestTenant.UploadXmlAsync(
            client,
            token,
            "invoices.zip",
            CreateZip(replacementFirst ? entries.Reverse() : entries));

        response.Processed.Should().HaveCount(2);
        var originalId = response.Processed.Single(p => p.Filename.Contains("00000101", StringComparison.Ordinal)).InvoiceId;
        (await tenant.LoadInvoiceAsync(originalId)).LifecycleStatus.Should().Be(LifecycleStatus.REPLACED);
        (await SumAsync(client, token, string.Empty)).Should().Be(ReplacementAmount);
    }

    [IntegrationFact]
    public async Task Original_Entered_By_Manual_Key_After_Its_Replacement_Should_Be_Replaced()
    {
        await using var tenant = await CreateTenantAsync();
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);

        await UploadAsync(client, token, "replacement.xml", ReplacementXml());
        var originalId = await UploadAsync(client, token, "scan.pdf", InvoicePdfFactory.CreateBlankScannedPdf());
        (await tenant.LoadInvoiceAsync(originalId)).LifecycleStatus.Should().Be(LifecycleStatus.ORIGINAL);

        using var updated = await SendAsync(client, HttpMethod.Patch, $"/api/v1/invoices/{originalId}/manual-key", token, new
        {
            sellerTaxCode = SellerTaxCode,
            templateCode = "2",
            serialCode = "C26MRL",
            invoiceNumber = OriginalNumber,
            issueDate = "2026-11-25",
            totalAmount = OriginalAmount
        });

        updated.StatusCode.Should().Be(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        (await tenant.LoadInvoiceAsync(originalId)).LifecycleStatus.Should().Be(LifecycleStatus.REPLACED);
    }

    [IntegrationTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Retry_Checks_On_Either_Invoice_Should_Repair_A_Pair_Stored_Before_The_Fix(bool retryReplacement)
    {
        await using var tenant = await CreateTenantAsync();
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);

        var originalId = await UploadAsync(client, token, "original.xml", OriginalXml());
        var replacementId = await UploadAsync(client, token, "replacement.xml", ReplacementXml());
        await SetLifecycleStatusAsync(originalId, LifecycleStatus.ORIGINAL);

        using var retried = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/v1/invoices/{(retryReplacement ? replacementId : originalId)}/retry-checks",
            token);

        retried.StatusCode.Should().Be(HttpStatusCode.OK);
        (await tenant.LoadInvoiceAsync(originalId)).LifecycleStatus.Should().Be(LifecycleStatus.REPLACED);
    }

    private async Task SetLifecycleStatusAsync(Guid invoiceId, LifecycleStatus status)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Invoices.SingleAsync(i => i.Id == invoiceId)).LifecycleStatus = status;
        await db.SaveChangesAsync();
    }

    private static byte[] CreateZip(IEnumerable<(string Name, byte[] Data)> entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(data);
            }
        }

        return buffer.ToArray();
    }

    private Task<UploadTestTenant> CreateTenantAsync() =>
        UploadTestTenant.CreateAsync(_factory, "Replacement Lifecycle", (SellerTaxCode, SellerName));

    private static byte[] OriginalXml() => InvoiceXml(OriginalNumber, OriginalAmount, relatedInvoiceXml: null);

    private static byte[] ReplacementXml() => InvoiceXml(
        ReplacementNumber,
        ReplacementAmount,
        "<TTHDLQuan><TCHDon>1</TCHDon><LHDCLQuan>1</LHDCLQuan><KHMSHDCLQuan>2</KHMSHDCLQuan>" +
        $"<KHHDCLQuan>C26MRL</KHHDCLQuan><SHDCLQuan>{OriginalNumber}</SHDCLQuan><NLHDCLQuan>2026-11-25</NLHDCLQuan></TTHDLQuan>");

    private static byte[] InvoiceXml(string invoiceNumber, decimal amount, string? relatedInvoiceXml) =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: SellerTaxCode,
            certCommonName: SellerName,
            serialCode: "C26MRL",
            invoiceNumber: invoiceNumber,
            totalAmount: amount,
            issuer: TestPki.SharedRoot,
            dlhdonId: $"LIFECYCLE{invoiceNumber}",
            buyerTaxCode: "0105555555",
            relatedInvoiceXml: relatedInvoiceXml).XmlBytes;

    private static byte[] Tamper(byte[] xml) =>
        Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(xml).Replace("Hoa tươi", "Hoa giả", StringComparison.Ordinal));

    private static async Task<Guid> UploadAsync(HttpClient client, string token, string fileName, byte[] content)
    {
        var response = await UploadTestTenant.UploadXmlAsync(client, token, fileName, content);
        response.Rejected.Should().BeEmpty();
        return response.Processed.Should().ContainSingle().Which.InvoiceId;
    }

    private static async Task<decimal> SumAsync(HttpClient client, string token, string search)
    {
        using var response = await SendAsync(client, HttpMethod.Get, $"/api/v1/invoices?search={search}", token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<InvoiceListResponse>())!.TotalAmountSum;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }
}
