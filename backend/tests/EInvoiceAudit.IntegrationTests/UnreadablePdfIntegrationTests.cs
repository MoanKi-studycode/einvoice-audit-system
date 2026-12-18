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

public class UnreadablePdfIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string Html = "<!DOCTYPE html><html><body><script>alert(1)</script></body></html>";

    private readonly ApiWebApplicationFactory _factory;

    public UnreadablePdfIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    public static TheoryData<string> UnreadableContents => new()
    {
        "%PDF-1.4\n" + Html,
        "%PDF-1.4\n" + Html + "\n%%EOF\n",
        "%PDF-1.4\n",
        "%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n" + Html
    };

    [IntegrationTheory]
    [MemberData(nameof(UnreadableContents))]
    public async Task A_File_That_Only_Pretends_To_Be_A_Pdf_Should_Be_Rejected_And_Not_Stored(string content)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Fake Pdf");

        var (status, body) = await UploadAsync(tenant, ("fake.pdf", Encoding.ASCII.GetBytes(content)));

        status.Should().Be(HttpStatusCode.BadRequest, body);
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be("PDF_UNREADABLE");
        (await CountInvoicesAsync(tenant)).Should().Be(0);
    }

    [IntegrationFact]
    public async Task An_Unreadable_Pdf_In_A_Batch_Should_Not_Stop_A_Scanned_Pdf()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Fake And Scanned Pdf");

        var (status, body) = await UploadAsync(
            tenant,
            ("fake.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n" + Html)),
            ("scan.pdf", InvoicePdfFactory.CreateBlankScannedPdf()));

        status.Should().Be(HttpStatusCode.OK, body);
        var result = JsonSerializer.Deserialize<BatchUploadResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        result.Processed.Should().ContainSingle().Which.Should().Match<ProcessedFileItemDto>(
            p => p.Filename == "scan.pdf" && p.AuditStatus == "MANUAL_REVIEW");
        result.Rejected.Should().ContainSingle().Which.Should().Match<RejectedFileItemDto>(
            r => r.Filename == "fake.pdf" && r.ErrorCode == "PDF_UNREADABLE");
        (await CountInvoicesAsync(tenant)).Should().Be(1);
    }

    private async Task<int> CountInvoicesAsync(UploadTestTenant tenant)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Invoices.IgnoreQueryFilters().CountAsync(i => i.CompanyId == tenant.CompanyId);
    }

    private async Task<(HttpStatusCode Status, string Body)> UploadAsync(
        UploadTestTenant tenant,
        params (string Name, byte[] Content)[] files)
    {
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        using var form = new MultipartFormDataContent();
        foreach (var (name, content) in files)
        {
            form.Add(new ByteArrayContent(content), "files", name);
        }

        form.Add(new StringContent("OUTPUT"), "direction");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/invoices/upload") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
