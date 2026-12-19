using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class TaxRiskRadarApiIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string Radar = "/api/v1/reports/tax-risk-radar";
    private const string Thresholds = "/api/v1/admin/risk-thresholds";
    private const string PersonalTaxCode = "079123456789";
    private const string MaskedTaxCode = "079******789";

    private readonly ApiWebApplicationFactory _factory;

    public TaxRiskRadarApiIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Radar_Should_Filter_Page_And_Count_Each_Invoice_Once()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Radar Filter");
        await using var other = await UploadTestTenant.CreateAsync(_factory, "Radar Filter Other");
        await SeedAsync(tenant);
        await SeedAsync(other);
        using var client = await LoginAsync(tenant.Email);

        var all = await GetAsync(client, Period());
        all.GetProperty("totalCount").GetInt32().Should().Be(4);
        Rules(all).Should().BeEquivalentTo("TAX_CASHLESS_SINGLE", "TAX_SPLIT_INVOICE_DAY", "TAX_LATE_SIGNING", "ANOMALY_NUMBER_GAP");
        Severities(all).Should().Equal("HIGH", "HIGH", "MEDIUM", "INFO");
        var kpis = all.GetProperty("kpis");
        kpis.GetProperty("totalFindings").GetInt32().Should().Be(4);
        kpis.GetProperty("reviewAmountVnd").GetDecimal().Should().Be(16_000_000m);
        kpis.GetProperty("signingAndCashlessCount").GetInt32().Should().Be(2);
        kpis.GetProperty("splitGroupCount").GetInt32().Should().Be(1);
        all.GetProperty("unevaluated").EnumerateArray().Single(u => u.GetProperty("reason").GetString() == "SIGNING_TIME_UNAVAILABLE")
            .GetProperty("invoiceCount").GetInt32().Should().Be(4);

        Rules(await GetAsync(client, Period("severity=HIGH"))).Should().HaveCount(2);
        Rules(await GetAsync(client, Period("ruleCode=TAX_LATE_SIGNING"))).Should().Equal("TAX_LATE_SIGNING");
        Rules(await GetAsync(client, Period("severity=INFO&ruleCode=TAX_LATE_SIGNING"))).Should().BeEmpty();
        Rules(await GetAsync(client, Period("direction=OUTPUT"))).Should().Equal("ANOMALY_NUMBER_GAP");
        Rules(await GetAsync(client, "fromDate=2026-02-01&toDate=2026-02-28&direction=INPUT")).Should().BeEmpty();

        var pages = new List<string>();
        for (var page = 1; page <= 2; page++)
        {
            var part = await GetAsync(client, Period($"page={page}&pageSize=3"));
            part.GetProperty("kpis").GetRawText().Should().Be(kpis.GetRawText());
            pages.AddRange(part.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()!));
        }

        pages.Should().HaveCount(4).And.OnlyHaveUniqueItems();
        var beyond = await GetAsync(client, Period("page=2147483647&pageSize=100"));
        beyond.GetProperty("items").GetArrayLength().Should().Be(0);
        beyond.GetProperty("totalCount").GetInt32().Should().Be(4);
    }

    [IntegrationFact]
    public async Task Radar_Should_Return_The_Legal_Basis_And_Linked_Invoices()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Radar Basis");
        await SeedAsync(tenant);
        using var client = await LoginAsync(tenant.Email);

        var late = (await GetAsync(client, Period("ruleCode=TAX_LATE_SIGNING"))).GetProperty("items")[0];

        var basis = late.GetProperty("legalBases")[0];
        basis.GetProperty("document").GetString().Should().Be("Nghị định 123/2020/NĐ-CP");
        basis.GetProperty("provision").GetString().Should().Contain("điểm c khoản 7 Điều 1 Nghị định 70/2025/NĐ-CP");
        basis.GetProperty("effectiveFrom").GetString().Should().Be("2025-06-01");
        var invoiceId = late.GetProperty("invoices")[0].GetProperty("id").GetGuid();
        (await client.GetAsync($"/api/v1/invoices/{invoiceId}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [IntegrationTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Owner_Response_Should_Follow_The_Masking_Setting(bool maskingEnabled)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Radar Mask");
        await tenant.SetMaskSensitiveFieldsForOwnerAsync(maskingEnabled);
        await SeedAsync(tenant);
        var (_, ownerEmail) = await tenant.AddUserAsync(UserRole.OWNER);
        using var owner = await LoginAsync(ownerEmail);
        using var accountant = await LoginAsync(tenant.Email);

        var ownerBody = (await GetAsync(owner, Period())).GetRawText();

        ownerBody.Contains(PersonalTaxCode).Should().Be(!maskingEnabled);
        ownerBody.Contains(MaskedTaxCode).Should().Be(maskingEnabled);
        (await GetAsync(accountant, Period())).GetRawText().Should().Contain(PersonalTaxCode);
    }

    [IntegrationTheory]
    [InlineData("fromDate=2026-03-02&toDate=2026-03-01", "INVALID_DATE_RANGE")]
    [InlineData("severity=CRITICAL", "INVALID_REQUEST_FORMAT")]
    [InlineData("ruleCode=99", "INVALID_REQUEST_FORMAT")]
    [InlineData("fromDate=31-12-2026", "INVALID_REQUEST_FORMAT")]
    [InlineData("page=0", "VALIDATION_ERROR")]
    [InlineData("pageSize=0", "VALIDATION_ERROR")]
    [InlineData("pageSize=101", "VALIDATION_ERROR")]
    public async Task Radar_Should_Reject_Invalid_Parameters(string query, string errorCode)
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Radar Invalid");
        using var client = await LoginAsync(tenant.Email);

        using var response = await client.GetAsync($"{Radar}?{query}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().Should().Be(errorCode);
    }

    [IntegrationFact]
    public async Task Thresholds_Should_Be_Admin_Only_And_Require_Login()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Radar Roles");
        var (_, ownerEmail) = await tenant.AddUserAsync(UserRole.OWNER);
        foreach (var email in new[] { tenant.Email, ownerEmail })
        {
            using var client = await LoginAsync(email);
            (await client.GetAsync(Radar)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.GetAsync(Thresholds)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.PutAsJsonAsync(Thresholds, ValidThresholds())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        using var anonymous = _factory.CreateClient();
        (await anonymous.GetAsync(Radar)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync(Thresholds)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [IntegrationFact]
    public async Task Threshold_Update_Should_Change_The_Radar_Keep_Other_Settings_And_Be_Logged()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Radar Threshold");
        await tenant.SetMaskSensitiveFieldsForOwnerAsync(false);
        await SeedAsync(tenant);
        var (adminId, adminEmail) = await tenant.AddUserAsync(UserRole.ADMIN);
        using var admin = await LoginAsync(adminEmail);
        var before = await admin.GetFromJsonAsync<JsonElement>(Thresholds);
        before.GetProperty("cashlessThresholdVnd").GetDecimal().Should().Be(5_000_000m);
        before.GetProperty("officeHoursEnd").GetString().Should().Be("17:30:00");

        using var update = await admin.PutAsJsonAsync(Thresholds, ValidThresholds());

        update.StatusCode.Should().Be(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
        Rules(await GetAsync(admin, Period("direction=INPUT"))).Should().BeEmpty();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var company = await db.Companies.AsNoTracking().SingleAsync(c => c.Id == tenant.CompanyId);
        company.TaxCode.Should().Be("0105555555");
        var settings = CompanySettings.Parse(company.SettingsJson);
        settings.MaskSensitiveFieldsForOwner.Should().BeFalse();
        settings.Risk.PublicHolidays.Should().Equal(new DateOnly(2026, 3, 5), new DateOnly(2026, 3, 6));
        var log = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.UserId == adminId && a.Action == "CONFIG_UPDATE");
        using var details = JsonDocument.Parse(log.PayloadJson!);
        details.RootElement.GetProperty("before").GetProperty("cashlessThresholdVnd").GetDecimal().Should().Be(5_000_000m);
        details.RootElement.GetProperty("after").GetProperty("cashlessThresholdVnd").GetDecimal().Should().Be(50_000_000m);
    }

    [IntegrationFact]
    public async Task Invalid_Thresholds_Should_Be_Rejected_And_Not_Saved()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Radar Threshold Bad");
        var (adminId, adminEmail) = await tenant.AddUserAsync(UserRole.ADMIN);
        using var admin = await LoginAsync(adminEmail);
        var before = (await admin.GetFromJsonAsync<JsonElement>(Thresholds)).GetRawText();

        using var response = await admin.PutAsJsonAsync(Thresholds, new { cashlessThresholdVnd = 0 });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("errorCode").GetString().Should().Be("VALIDATION_ERROR");
        problem.GetProperty("errors").EnumerateObject().Should().HaveCount(7);
        (await admin.GetFromJsonAsync<JsonElement>(Thresholds)).GetRawText().Should().Be(before);
        (await tenant.CountAuditLogsAsync(adminId, "CONFIG_UPDATE")).Should().Be(0);
    }

    private static object ValidThresholds() => new
    {
        cashlessThresholdVnd = 50_000_000,
        workingWeek = "MON_FRI",
        publicHolidays = new[] { "2026-03-06", "2026-03-05", "2026-03-06" },
        replacedAdjustedRatioThresholdPct = 40,
        officeHoursStart = "07:30:00",
        officeHoursEnd = "18:00:00",
        offHoursRatioThresholdPct = 60
    };

    private static string Period(string? extra = null) =>
        "fromDate=2026-03-01&toDate=2026-03-31" + (extra is null ? string.Empty : "&" + extra);

    private static IEnumerable<string> Rules(JsonElement response) =>
        response.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("ruleCode").GetString()!);

    private static IEnumerable<string> Severities(JsonElement response) =>
        response.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("severity").GetString()!);

    private static async Task<JsonElement> GetAsync(HttpClient client, string query)
    {
        using var response = await client.GetAsync($"{Radar}?{query}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await UploadTestTenant.LoginAsync(client, email));
        return client;
    }

    private async Task SeedAsync(UploadTestTenant tenant)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Invoices.AddRange(
            Build(tenant, 1, 10_000_000m, "TM", signed: new DateTimeOffset(2026, 3, 9, 2, 0, 0, TimeSpan.Zero)),
            Build(tenant, 2, 3_000_000m, "TM"),
            Build(tenant, 3, 3_000_000m, "CK"),
            Build(tenant, 10, 1_000_000m, "CK", InvoiceDirection.OUTPUT),
            Build(tenant, 12, 1_000_000m, "CK", InvoiceDirection.OUTPUT));
        await db.SaveChangesAsync();
    }

    private static Invoice Build(
        UploadTestTenant tenant,
        int number,
        decimal amount,
        string method,
        InvoiceDirection direction = InvoiceDirection.INPUT,
        DateTimeOffset? signed = null) =>
        new()
        {
            CompanyId = tenant.CompanyId,
            Direction = direction,
            TemplateCode = "1",
            SerialCode = "C26TRR",
            InvoiceNumber = number.ToString("D8"),
            IssueDate = new DateOnly(2026, 3, 4),
            SigningTime = signed,
            PaymentMethod = method,
            SellerTaxCode = direction == InvoiceDirection.INPUT ? PersonalTaxCode : "0105555555",
            SellerName = $"Hộ kinh doanh giả lập {PersonalTaxCode}",
            TotalAmount = amount,
            AuditStatus = AuditStatus.VERIFIED
        };
}
