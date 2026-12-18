using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FluentAssertions;

namespace EInvoiceAudit.IntegrationTests;

public class EmptyErrorBodyIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private readonly ApiWebApplicationFactory _factory;

    public EmptyErrorBodyIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationTheory]
    [InlineData("GET", "/api/v1/invoices/abc", null, 404, "NOT_FOUND")]
    [InlineData("GET", "/api/v1/khong-co", null, 404, "NOT_FOUND")]
    [InlineData("PUT", "/api/v1/auth/login", null, 405, "METHOD_NOT_ALLOWED")]
    [InlineData("POST", "/api/v1/invoices/upload", "application/json", 415, "UNSUPPORTED_MEDIA_TYPE")]
    [InlineData("POST", "/api/v1/auth/login", "text/plain", 415, "UNSUPPORTED_MEDIA_TYPE")]
    public async Task Errors_Raised_Before_A_Controller_Runs_Should_Return_Problem_Json(
        string method,
        string url,
        string? contentType,
        int expectedStatus,
        string expectedErrorCode)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Empty Error Body");
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tenant.LoginAsync(client));
        if (contentType is not null)
        {
            request.Content = new StringContent("{}", Encoding.UTF8, contentType);
        }

        using var response = await client.SendAsync(request);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be((HttpStatusCode)expectedStatus, body);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("type").GetString().Should().Be($"https://httpstatuses.com/{expectedStatus}");
        problem.RootElement.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(expectedStatus);
        problem.RootElement.GetProperty("detail").GetString().Should().NotBeNullOrWhiteSpace();
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be(expectedErrorCode);
    }
}
