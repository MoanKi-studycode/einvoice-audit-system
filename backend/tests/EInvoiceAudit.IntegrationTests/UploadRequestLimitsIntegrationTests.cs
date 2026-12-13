using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class UploadRequestLimitsIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string SellerTaxCode = "0105555555";
    private const string SellerName = "CÔNG TY TNHH GIỚI HẠN YÊU CẦU";

    private readonly ApiWebApplicationFactory _factory;

    public UploadRequestLimitsIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationTheory]
    [InlineData(UserRole.ACCOUNTANT)]
    [InlineData(UserRole.ADMIN)]
    public async Task Upload_Limits_Endpoint_Should_Return_The_Effective_Defaults(UserRole role)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Upload Limits", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var user = await tenant.AddUserAsync(role);
        var token = await UploadTestTenant.LoginAsync(client, user.Email);

        using var response = await SendAsync(client, token, HttpMethod.Get, "/api/v1/invoices/upload-limits");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var limits = await response.Content.ReadFromJsonAsync<UploadLimitsDto>();
        limits.Should().Be(new UploadLimitsDto(
            MaxFileMegabytes: 10,
            MaxZipUncompressedMegabytes: 50,
            MaxZipEntries: 200,
            MaxBatchFiles: 500,
            MaxBatchUncompressedMegabytes: 200,
            MaxRequestMegabytes: UploadRequestLimits.MaxRequestMegabytes));
    }

    [IntegrationFact]
    public async Task Upload_Limits_Endpoint_Should_Be_Forbidden_For_Owner()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Upload Limits Owner", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var owner = await tenant.AddUserAsync(UserRole.OWNER);
        var token = await UploadTestTenant.LoginAsync(client, owner.Email);

        using var response = await SendAsync(client, token, HttpMethod.Get, "/api/v1/invoices/upload-limits");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await AssertProblemAsync(response, 403, "FORBIDDEN");
    }

    [IntegrationTheory]
    [InlineData("/api/v1/invoices/upload", "files", "oversized.zip")]
    [InlineData("/api/v1/reconciliation/run", "file", "oversized.xlsx")]
    public async Task Requests_Above_The_Shared_Limit_Should_Get_A_413_Problem_Before_Processing(
        string url,
        string fieldName,
        string fileName)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Oversized Request", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);

        using var response = await PostOversizedAsync(client, token, url, fieldName, fileName);

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        await AssertProblemAsync(response, 413, UploadRequestLimits.PayloadTooLargeErrorCode, "60 MB");
        (await tenant.CountAuditLogsAsync(tenant.UserId, "SECURITY_REJECTED")).Should().Be(0);
        (await CountInvoicesAsync(tenant.CompanyId)).Should().Be(0);
    }

    [IntegrationFact]
    public async Task Attach_Xml_Above_The_Shared_Limit_Should_Get_A_413_Problem()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Oversized Attach", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);

        using var response = await PostOversizedAsync(
            client, token, $"/api/v1/invoices/{Guid.NewGuid()}/attach-xml", "file", "oversized.xml");

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        await AssertProblemAsync(response, 413, UploadRequestLimits.PayloadTooLargeErrorCode, "60 MB");
    }

    [IntegrationFact]
    public async Task Validation_Errors_Should_Return_Vietnamese_Field_Messages()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Vietnamese Validation", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var admin = await tenant.AddUserAsync(UserRole.ADMIN);
        var token = await UploadTestTenant.LoginAsync(client, admin.Email);

        using var response = await SendAsync(client, token, HttpMethod.Post, "/api/v1/admin/users",
            JsonContent.Create(new { email = "khong-hop-le", password = "123", fullName = "", role = "ACCOUNTANT" }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var problem = await AssertProblemAsync(response, 400, "VALIDATION_ERROR");
        var messages = problem.RootElement.GetProperty("errors").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(v => v.GetString()!).ToList());
        messages.Keys.Should().BeEquivalentTo("Email", "Password", "FullName");
        messages["Email"].Should().Equal("Email không đúng định dạng.");
        messages["Password"].Should().Equal("Mật khẩu phải có ít nhất 8 ký tự.");
        messages["FullName"].Should().Equal("Vui lòng nhập họ tên.");
    }

    [IntegrationTheory]
    [InlineData("{ \"email\": ")]
    [InlineData("{ \"email\": \"a@b.vn\", \"password\": \"Secret@123\", \"fullName\": \"A\", \"role\": \"KHONG_CO\" }")]
    public async Task Malformed_Json_Should_Return_An_Invalid_Request_Format_Problem(string body)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Malformed Json", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var admin = await tenant.AddUserAsync(UserRole.ADMIN);
        var token = await UploadTestTenant.LoginAsync(client, admin.Email);

        using var response = await SendAsync(client, token, HttpMethod.Post, "/api/v1/admin/users",
            new StringContent(body, Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var problem = await AssertProblemAsync(response, 400, "INVALID_REQUEST_FORMAT");
        var raw = problem.RootElement.GetRawText();
        raw.Should().NotContain("System.").And.NotContain("could not be converted");
        problem.RootElement.GetProperty("errors").EnumerateObject()
            .SelectMany(p => p.Value.EnumerateArray().Select(v => v.GetString()))
            .Should().NotBeEmpty().And.OnlyContain(m => m == "Giá trị không hợp lệ hoặc sai định dạng.");
    }

    private async Task<int> CountInvoicesAsync(Guid companyId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Invoices.IgnoreQueryFilters().CountAsync(i => i.CompanyId == companyId);
    }

    private static async Task<HttpResponseMessage> PostOversizedAsync(
        HttpClient client,
        string token,
        string url,
        string fieldName,
        string fileName)
    {
        var multipart = new MultipartFormDataContent
        {
            { new StringContent("INPUT"), "direction" },
            { new StringContent("2026-01-01"), "periodFrom" },
            { new StringContent("2026-01-31"), "periodTo" },
        };
        var payload = new ByteArrayContent(new byte[(int)UploadRequestLimits.MaxRequestBytes + 1024]);
        payload.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        multipart.Add(payload, fieldName, fileName);
        return await SendAsync(client, token, HttpMethod.Post, url, multipart);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        string token,
        HttpMethod method,
        string url,
        HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<JsonDocument> AssertProblemAsync(
        HttpResponseMessage response,
        int status,
        string errorCode,
        string? detailContains = null)
    {
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(status);
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be(errorCode);
        if (detailContains is not null)
        {
            problem.RootElement.GetProperty("detail").GetString().Should().Contain(detailContains);
        }

        return problem;
    }
}
