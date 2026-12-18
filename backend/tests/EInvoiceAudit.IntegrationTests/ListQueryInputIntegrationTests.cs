using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;

namespace EInvoiceAudit.IntegrationTests;

public class ListQueryInputIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string SellerTaxCode = "0312345667";
    private const string SellerName = "CÔNG TY TNHH TRANG RẤT LỚN";

    private readonly ApiWebApplicationFactory _factory;

    public ListQueryInputIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationTheory]
    [InlineData("/api/v1/invoices?page=2147483647&pageSize=100")]
    [InlineData("/api/v1/invoices?page=21474838&pageSize=100")]
    [InlineData("/api/v1/invoices?page=2&pageSize=100")]
    [InlineData("/api/v1/admin/audit-logs?page=2147483647&pageSize=200")]
    public async Task A_Page_Past_The_End_Should_Be_Empty_And_Keep_The_Total(string url)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Huge Page", (SellerTaxCode, SellerName));
        using var client = await CreateAdminClientAsync(tenant);

        using var response = await client.GetAsync(url);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("items").GetArrayLength().Should().Be(0);
        json.RootElement.GetProperty("totalCount").GetInt32().Should().BeGreaterThan(0);
    }

    [IntegrationTheory]
    [InlineData("/api/v1/invoices?search=a%00b")]
    [InlineData("/api/v1/admin/audit-logs?action=a%00b")]
    public async Task A_Nul_Character_In_A_Filter_Should_Return_400(string url)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Nul Search", (SellerTaxCode, SellerName));
        using var client = await CreateAdminClientAsync(tenant);

        using var response = await client.GetAsync(url);

        await AssertInvalidRequestAsync(response);
    }

    [IntegrationFact]
    public async Task A_Nul_Character_In_A_Login_Email_Should_Not_Return_500()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { email = "a\0b@local.test", password = UploadTestTenant.Password });

        await AssertInvalidRequestAsync(response);
    }

    private static async Task AssertInvalidRequestAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be("INVALID_REQUEST_FORMAT");
    }

    private async Task<HttpClient> CreateAdminClientAsync(UploadTestTenant tenant)
    {
        var client = _factory.CreateClient();
        var accountantToken = await tenant.LoginAsync(client);
        await UploadTestTenant.UploadXmlAsync(client, accountantToken, "one.xml", Xml());
        var (_, email) = await tenant.AddUserAsync(UserRole.ADMIN);
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await UploadTestTenant.LoginAsync(client, email));
        return client;
    }

    private static byte[] Xml() =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: SellerTaxCode,
            certCommonName: SellerName,
            serialCode: "C26MHP",
            invoiceNumber: "00000671",
            issuer: TestPki.SharedRoot,
            dlhdonId: "HUGEPAGE671",
            buyerTaxCode: "0105555555").XmlBytes;
}
