using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class UploadBatchIsolationIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string SellerTaxCode = "0312345663";
    private const string SellerName = "CÔNG TY TNHH LÔ CÓ TỆP HỎNG";
    private const decimal AmountTooLargeForStorage = 99_999_999_999_999_999_999m;

    private readonly ApiWebApplicationFactory _factory;

    public UploadBatchIsolationIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task One_Entry_That_Cannot_Be_Saved_Should_Not_Stop_The_Rest_Of_The_Zip()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Poison Batch", (SellerTaxCode, SellerName));
        var zip = ZipFactory.Create(
            ("1.xml", Xml("00000631")),
            ("2.xml", Xml("00000632")),
            ("3.xml", Xml("00000633")),
            ("4.xml", Xml("00000634", AmountTooLargeForStorage)),
            ("5.xml", Xml("00000635")));

        var (status, body) = await UploadAsync(tenant, ("poison.zip", zip));

        status.Should().Be(HttpStatusCode.OK, body);
        var result = Deserialize(body);
        result.TotalFilesReceived.Should().Be(5);
        result.Processed.Select(p => p.Filename).Should().Equal("1.xml", "2.xml", "3.xml", "5.xml");
        result.Rejected.Should().ContainSingle().Which.Filename.Should().Be("4.xml");
        (await LoadNumbersAsync(tenant)).Should().Equal("00000631", "00000632", "00000633", "00000635");
    }

    [IntegrationFact]
    public async Task Loose_Files_That_Are_Only_Broken_Should_Be_Rejected_One_By_One()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Broken Loose", (SellerTaxCode, SellerName));

        var (status, body) = await UploadAsync(
            tenant,
            ("zero.xml", Array.Empty<byte>()),
            ("notes.xml", Encoding.UTF8.GetBytes("plain text")),
            ("broken.zip", new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x00 }),
            ("good.xml", Xml("00000636")));

        status.Should().Be(HttpStatusCode.OK, body);
        var result = Deserialize(body);
        result.Processed.Should().ContainSingle().Which.Filename.Should().Be("good.xml");
        result.Rejected.Select(r => (r.Filename, r.ErrorCode)).Should().Equal(
            ("zero.xml", "EMPTY_FILE"),
            ("notes.xml", "INVALID_MAGIC_BYTES"),
            ("broken.zip", "INVALID_ZIP_ARCHIVE"));
        (await tenant.CountAuditLogsAsync(tenant.UserId, "SECURITY_REJECTED")).Should().Be(3);
    }

    [IntegrationFact]
    public async Task A_Single_Empty_File_Should_Still_Return_A_Problem()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Single Empty", (SellerTaxCode, SellerName));

        var (status, body) = await UploadAsync(tenant, ("zero.xml", Array.Empty<byte>()));

        status.Should().Be(HttpStatusCode.BadRequest, body);
        body.Should().Contain("EMPTY_FILE");
    }

    [IntegrationFact]
    public async Task A_Zip_Slip_Attack_Should_Still_Reject_The_Whole_Batch()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Slip Batch", (SellerTaxCode, SellerName));

        var (status, body) = await UploadAsync(
            tenant,
            ("good.xml", Xml("00000637")),
            ("slip.zip", ZipFactory.Create(("../evil.xml", Xml("00000638")))));

        status.Should().Be(HttpStatusCode.BadRequest, body);
        body.Should().Contain("ZIP_SLIP_DETECTED");
        (await LoadNumbersAsync(tenant)).Should().BeEmpty();
    }

    private async Task<(HttpStatusCode Status, string Body)> UploadAsync(
        UploadTestTenant tenant,
        params (string Name, byte[] Data)[] files)
    {
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent("INPUT"), "direction");
        foreach (var (name, data) in files)
        {
            multipart.Add(new ByteArrayContent(data), "files", name);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/invoices/upload") { Content = multipart };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static BatchUploadResponse Deserialize(string body) =>
        JsonSerializer.Deserialize<BatchUploadResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private async Task<List<string>> LoadNumbersAsync(UploadTestTenant tenant)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Invoices.AsNoTracking()
            .Where(i => i.CompanyId == tenant.CompanyId)
            .OrderBy(i => i.InvoiceNumber)
            .Select(i => i.InvoiceNumber)
            .ToListAsync();
    }

    private static byte[] Xml(string invoiceNumber, decimal totalAmount = 300_000m) =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: SellerTaxCode,
            certCommonName: SellerName,
            serialCode: "C26MPB",
            invoiceNumber: invoiceNumber,
            totalAmount: totalAmount,
            issuer: TestPki.SharedRoot,
            dlhdonId: $"POISON{invoiceNumber}",
            buyerTaxCode: "0105555555").XmlBytes;
}
