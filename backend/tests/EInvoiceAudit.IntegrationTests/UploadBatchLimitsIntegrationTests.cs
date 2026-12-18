using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public sealed class UploadBatchLimitsApiFactory : ApiWebApplicationFactory
{
    public const int MaxBatchFiles = 4;
    public const int MaxBatchUncompressedMb = 1;

    protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration() =>
        new Dictionary<string, string?>
        {
            ["UPLOAD_MAX_BATCH_FILES"] = MaxBatchFiles.ToString(),
            ["UPLOAD_MAX_BATCH_UNCOMPRESSED_MB"] = MaxBatchUncompressedMb.ToString()
        };
}

public class UploadBatchLimitsIntegrationTests : IClassFixture<UploadBatchLimitsApiFactory>
{
    private const int Kb = 1024;
    private const string SellerTaxCode = "0104444555";
    private const string SellerName = "CÔNG TY TNHH GIỚI HẠN LÔ";
    private const string SecurityRejected = "SECURITY_REJECTED";

    private readonly UploadBatchLimitsApiFactory _factory;

    public UploadBatchLimitsIntegrationTests(UploadBatchLimitsApiFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Many_Small_Zips_Whose_Total_Uncompressed_Size_Exceeds_The_Batch_Limit_Should_Be_Rejected_And_Audited()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Batch Size", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        var zips = Enumerable.Range(1, 3)
            .Select(i => ($"bomb-{i}.zip", CreateZip(($"padding-{i}.xml", WhitespaceXml(400 * Kb)))))
            .ToArray();
        zips.Should().OnlyContain(z => z.Item2.Length < 10 * Kb);

        using var response = await UploadAsync(client, token, zips);

        await AssertRejectedAsync(response, UploadBatchBudget.TooLargeErrorCode);
        (await tenant.CountAuditLogsAsync(tenant.UserId, SecurityRejected)).Should().Be(1);
        (await LoadAuditPayloadsAsync(tenant)).Should().ContainSingle()
            .Which.Should().Contain(UploadBatchBudget.TooLargeErrorCode).And.Contain("bomb-3.zip");
        (await CountInvoicesAsync(tenant)).Should().Be(0);
    }

    [IntegrationFact]
    public async Task Many_Small_Zips_Whose_Total_Entry_Count_Exceeds_The_Batch_Limit_Should_Be_Rejected_And_Audited()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Batch Entries", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);

        using var response = await UploadAsync(
            client,
            token,
            ("first.zip", CreateZip(TinyEntries("a", 3))),
            ("second.zip", CreateZip(TinyEntries("b", 3))));

        await AssertRejectedAsync(response, UploadBatchBudget.TooManyFilesErrorCode);
        (await tenant.CountAuditLogsAsync(tenant.UserId, SecurityRejected)).Should().Be(1);
        (await LoadAuditPayloadsAsync(tenant)).Should().ContainSingle()
            .Which.Should().Contain(UploadBatchBudget.TooManyFilesErrorCode).And.Contain("second.zip");
        (await CountInvoicesAsync(tenant)).Should().Be(0);
    }

    [IntegrationFact]
    public async Task A_Multipart_Request_With_More_Parts_Than_The_Batch_Limit_Should_Be_Rejected_Before_Processing()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Batch Parts", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        var parts = TinyEntries("p", UploadBatchLimitsApiFactory.MaxBatchFiles + 1);

        using var response = await UploadAsync(client, token, parts);

        await AssertRejectedAsync(response, UploadBatchBudget.TooManyFilesErrorCode);
        (await tenant.CountAuditLogsAsync(tenant.UserId, SecurityRejected)).Should().Be(1);
        (await LoadAuditPayloadsAsync(tenant)).Should().ContainSingle()
            .Which.Should().Contain("\"fileCount\":5").And.Contain("\"limit\":4");
    }

    [IntegrationFact]
    public async Task A_Mixed_Batch_Within_The_Limits_Should_Still_Be_Processed()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Batch Ok", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);

        using var response = await UploadAsync(
            client,
            token,
            ("bundle.zip", CreateZip(("1C26TAA_00000501.xml", InvoiceXml("00000501")))),
            ("1C26TAA_00000502.xml", InvoiceXml("00000502")));

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var result = JsonSerializer.Deserialize<BatchUploadResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        result.Processed.Should().HaveCount(2);
        result.Rejected.Should().BeEmpty();
        (await tenant.CountAuditLogsAsync(tenant.UserId, SecurityRejected)).Should().Be(0);
    }

    private static async Task<HttpResponseMessage> UploadAsync(
        HttpClient client,
        string token,
        params (string Name, byte[] Data)[] files)
    {
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent("INPUT"), "direction");
        foreach (var (name, data) in files)
        {
            var part = new ByteArrayContent(data);
            part.Headers.ContentType = new MediaTypeHeaderValue(
                name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "application/zip" : "application/xml");
            multipart.Add(part, "files", name);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/invoices/upload") { Content = multipart };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task AssertRejectedAsync(HttpResponseMessage response, string errorCode)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be(errorCode);
    }

    private async Task<List<string>> LoadAuditPayloadsAsync(UploadTestTenant tenant)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var payloads = await db.AuditLogs.AsNoTracking()
            .Where(a => a.CompanyId == tenant.CompanyId && a.Action == SecurityRejected)
            .Select(a => a.PayloadJson)
            .ToListAsync();
        return payloads.Select(p => (p ?? string.Empty).Replace(" ", string.Empty)).ToList();
    }

    private async Task<int> CountInvoicesAsync(UploadTestTenant tenant)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Invoices.IgnoreQueryFilters().CountAsync(i => i.CompanyId == tenant.CompanyId);
    }

    private static (string Name, byte[] Data)[] TinyEntries(string prefix, int count) =>
        Enumerable.Range(1, count)
            .Select(i => ($"{prefix}-{i}.xml", Encoding.UTF8.GetBytes($"<?xml version=\"1.0\"?><HDon>{prefix}{i}</HDon>")))
            .ToArray();

    private static byte[] WhitespaceXml(int totalBytes)
    {
        var head = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><HDon>");
        var tail = Encoding.UTF8.GetBytes("</HDon>");
        var body = Enumerable.Repeat((byte)' ', totalBytes - head.Length - tail.Length);
        return head.Concat(body).Concat(tail).ToArray();
    }

    private static byte[] InvoiceXml(string invoiceNumber) =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: SellerTaxCode,
            certCommonName: SellerName,
            templateCode: "1",
            serialCode: "C26TAA",
            invoiceNumber: invoiceNumber,
            mccqt: null,
            issuer: TestPki.SharedRoot,
            dlhdonId: $"BATCH{invoiceNumber}").XmlBytes;

    private static byte[] CreateZip(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                using var entryStream = entry.Open();
                entryStream.Write(data);
            }
        }

        return stream.ToArray();
    }
}
