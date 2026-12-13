using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;

namespace EInvoiceAudit.IntegrationTests;

public class RawFileAccessIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string SellerTaxCode = "0103333333";
    private const string SellerName = "CÔNG TY TNHH TỆP GỐC";
    private const string DownloadAction = "DOWNLOAD";

    private readonly ApiWebApplicationFactory _factory;

    public RawFileAccessIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Owner_Should_Get_403_Problem_For_Original_File_Download_And_Zip_Export_Without_Audit_Log(bool maskSensitiveFieldsForOwner)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Raw File Owner", (SellerTaxCode, SellerName));
        await tenant.SetMaskSensitiveFieldsForOwnerAsync(maskSensitiveFieldsForOwner);
        using var client = _factory.CreateClient();
        var (invoiceId, fileId) = await UploadInvoiceAsync(tenant, client, "00000401");
        var owner = await tenant.AddUserAsync(UserRole.OWNER);
        var ownerToken = await UploadTestTenant.LoginAsync(client, owner.Email);

        using var download = await SendAsync(client, ownerToken, HttpMethod.Get, DownloadUrl(invoiceId, fileId));
        using var export = await SendAsync(client, ownerToken, HttpMethod.Post, "/api/v1/invoices/export-zip",
            new ExportZipRequest(new[] { invoiceId }));

        await AssertForbiddenProblemAsync(download);
        await AssertForbiddenProblemAsync(export);
        (await tenant.CountAuditLogsAsync(owner.Id, DownloadAction)).Should().Be(0);

        using var detail = await SendAsync(client, ownerToken, HttpMethod.Get, $"/api/v1/invoices/{invoiceId}");
        detail.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [IntegrationTheory]
    [InlineData(UserRole.ACCOUNTANT)]
    [InlineData(UserRole.ADMIN)]
    public async Task Admin_And_Accountant_Should_Still_Download_Original_Files_And_Export_Zip_With_Audit_Log(UserRole role)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Raw File Writer", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var xml = InvoiceXml("00000402");
        var (invoiceId, fileId) = await UploadInvoiceAsync(tenant, client, "00000402", xml);
        var user = await tenant.AddUserAsync(role);
        var token = await UploadTestTenant.LoginAsync(client, user.Email);

        using var download = await SendAsync(client, token, HttpMethod.Get, DownloadUrl(invoiceId, fileId));
        download.StatusCode.Should().Be(HttpStatusCode.OK);
        download.Content.Headers.ContentType!.MediaType.Should().Be("application/xml");
        (await download.Content.ReadAsByteArrayAsync()).Should().Equal(xml);

        using var export = await SendAsync(client, token, HttpMethod.Post, "/api/v1/invoices/export-zip",
            new ExportZipRequest(new[] { invoiceId }));
        export.StatusCode.Should().Be(HttpStatusCode.OK);
        export.Content.Headers.ContentType!.MediaType.Should().Be("application/zip");
        await using var zipStream = await export.Content.ReadAsStreamAsync();
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);
        archive.Entries.Should().ContainSingle(e => e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));

        (await tenant.CountAuditLogsAsync(user.Id, DownloadAction)).Should().Be(2);
    }

    private static string DownloadUrl(Guid invoiceId, Guid fileId) =>
        $"/api/v1/invoices/{invoiceId}/files/{fileId}/download";

    private static async Task<(Guid InvoiceId, Guid FileId)> UploadInvoiceAsync(
        UploadTestTenant tenant,
        HttpClient client,
        string invoiceNumber,
        byte[]? xml = null)
    {
        var accountantToken = await tenant.LoginAsync(client);
        var response = await UploadTestTenant.UploadXmlAsync(
            client, accountantToken, $"1C26TAA_{invoiceNumber}.xml", xml ?? InvoiceXml(invoiceNumber));
        var invoiceId = response.Processed.Should().ContainSingle().Subject.InvoiceId;
        var file = (await tenant.LoadFilesAsync(invoiceId)).Should().ContainSingle().Subject;
        return (invoiceId, file.Id);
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
            dlhdonId: $"RAW{invoiceNumber}").XmlBytes;

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        string token,
        HttpMethod method,
        string url,
        object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private static async Task AssertForbiddenProblemAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(403);
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be("FORBIDDEN");
    }
}
