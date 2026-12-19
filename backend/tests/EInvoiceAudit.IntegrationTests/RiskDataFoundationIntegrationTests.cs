using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace EInvoiceAudit.IntegrationTests;

public class RiskDataFoundationIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string PreviousMigration = "20261213054847_InvoiceAccentInsensitiveSearchText";
    private const string TemporaryDatabasePrefix = "einvoice_test_";

    private readonly ApiWebApplicationFactory _factory;

    public RiskDataFoundationIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationTheory]
    [InlineData("TM/CK", "TM/CK", "MIXED")]
    [InlineData("Tiền mặt", "Tiền mặt", "CASH")]
    [InlineData(null, null, "UNKNOWN")]
    public async Task Upload_Should_Store_And_Return_The_Declared_Payment_Method(string? declared, string? stored, string kind)
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Payment Method");
        var token = await tenant.LoginAsync(client);

        var id = await UploadAsync(client, token, declared);

        var detail = await GetDetailAsync(client, token, id);
        detail.GetProperty("paymentMethod").GetString().Should().Be(stored);
        detail.GetProperty("paymentMethodKind").GetString().Should().Be(kind);
        (await ScalarAsync($"SELECT payment_method FROM invoices WHERE id = '{id}'")).Should().Be(stored);
    }

    [IntegrationFact]
    public async Task Overlong_Payment_Method_Should_Be_Truncated_Instead_Of_Failing_The_Upload()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Payment Method Long");
        var token = await tenant.LoginAsync(client);

        var id = await UploadAsync(client, token, new string('x', 300));

        (await ScalarAsync($"SELECT payment_method FROM invoices WHERE id = '{id}'")).Should().Be(new string('x', 100));
    }

    [IntegrationFact]
    public async Task Company_Update_From_An_Older_Client_Should_Keep_Saved_Risk_Thresholds()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Risk Keys");
        var (_, adminEmail) = await tenant.AddUserAsync(UserRole.ADMIN);
        var token = await UploadTestTenant.LoginAsync(client, adminEmail);
        await ExecuteAsync($$$"""
            UPDATE companies SET settings_json = settings_json ||
                '{"cashlessThresholdVnd": 7000000, "workingWeek": "MON_SAT", "publicHolidays": ["2026-04-30"], "officeHoursStart": "07:30"}'::jsonb
            WHERE id = '{{{tenant.CompanyId}}}'
            """);

        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/admin/company")
        {
            Content = JsonContent.Create(new
            {
                name = "Risk Keys Co",
                taxCode = "0105555555",
                settings = new { roundingTolerance = 3, priceSpikeThresholdPct = 18, certExpiryAlertDays = new[] { 10 }, maskSensitiveFieldsForOwner = true }
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        using var saved = JsonDocument.Parse((await ScalarAsync($"SELECT settings_json::text FROM companies WHERE id = '{tenant.CompanyId}'"))!);
        saved.RootElement.GetProperty("priceSpikeThresholdPct").GetDecimal().Should().Be(18m);
        saved.RootElement.GetProperty("cashlessThresholdVnd").GetDecimal().Should().Be(7_000_000m);
        saved.RootElement.GetProperty("workingWeek").GetString().Should().Be("MON_SAT");
        saved.RootElement.GetProperty("publicHolidays")[0].GetString().Should().Be("2026-04-30");
        saved.RootElement.GetProperty("officeHoursStart").GetString().Should().Be("07:30");
    }

    [IntegrationFact]
    public async Task Migration_Should_Add_The_Column_Without_Changing_Existing_Rows()
    {
        using var _ = _factory.CreateClient();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var name = TemporaryDatabasePrefix + Guid.NewGuid().ToString("N");
        db.Database.SetConnectionString(new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString()) { Database = name }.ConnectionString);

        try
        {
            await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO companies (id, name, tax_code) VALUES ('11111111-1111-1111-1111-111111111111', 'Old Co', '0100000001');
                INSERT INTO invoices (id, company_id, direction, template_code, serial_code, invoice_number, issue_date, seller_tax_code, seller_name, total_amount, audit_status)
                VALUES ('22222222-2222-2222-2222-222222222222', '11111111-1111-1111-1111-111111111111', 'INPUT', '1', 'C26TAA', '00000001', '2026-03-06', '0100000002', 'Old Seller', 5000000, 'WARNING');
                INSERT INTO audit_checks (invoice_id, check_code, status, message) VALUES ('22222222-2222-2222-2222-222222222222', 'SIGNING_TIME', 'WARNING', 'x');
                """);
            var before = await SnapshotAsync(db);

            await db.Database.MigrateAsync();

            (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
            (await SnapshotAsync(db)).Should().Equal(before);
            (await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM invoices WHERE payment_method IS NULL").SingleAsync()).Should().Be(1);
            await db.Database.ExecuteSqlRawAsync("INSERT INTO companies (name, tax_code) VALUES ('New Co', '0100000003')");
            (await db.Database.SqlQueryRaw<string>("SELECT name || '=' || (settings_json->>'priceSpikeThresholdPct') AS \"Value\" FROM companies ORDER BY name").ToListAsync())
                .Should().Equal("New Co=30", "Old Co=15");
        }
        finally
        {
            if (db.Database.GetDbConnection().Database.StartsWith(TemporaryDatabasePrefix, StringComparison.Ordinal))
            {
                await db.Database.EnsureDeletedAsync();
            }
        }
    }

    private static Task<List<string>> SnapshotAsync(AppDbContext db) =>
        db.Database.SqlQueryRaw<string>("""
            SELECT (to_jsonb(i) - 'payment_method')::text AS "Value" FROM invoices i
            UNION ALL SELECT to_jsonb(a)::text FROM audit_checks a
            UNION ALL SELECT to_jsonb(c)::text FROM companies c WHERE c.name = 'Old Co'
            """).ToListAsync();

    private static async Task<Guid> UploadAsync(HttpClient client, string token, string? paymentMethod)
    {
        var xml = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(issuer: TestPki.SharedRoot, paymentMethod: paymentMethod).XmlBytes;
        var result = await UploadTestTenant.UploadXmlAsync(client, token, "payment.xml", xml);
        return result.Processed.Should().ContainSingle().Subject.InvoiceId;
    }

    private static async Task<JsonElement> GetDetailAsync(HttpClient client, string token, Guid id)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/invoices/{id}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<string?> ScalarAsync(string sql)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var connection = new NpgsqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync() as string;
    }

    private async Task ExecuteAsync(string sql)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var connection = new NpgsqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
