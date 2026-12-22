using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace EInvoiceAudit.IntegrationTests;

public class PaymentConfirmationIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string PreviousMigration = "20261219175945_InvoicePaymentMethodAndPriceSpikeDefault";
    private const string TemporaryDatabasePrefix = "einvoice_test_";
    private const string Endpoint = "/api/v1/invoices/payment-confirmations";

    private readonly ApiWebApplicationFactory _factory;

    public PaymentConfirmationIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Existing_Invoice_Should_Read_As_Unverified_Without_Writing_Anything()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Pay Legacy");
        var token = await tenant.LoginAsync(client);
        var id = await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT);

        var detail = await GetDetailAsync(client, token, id);

        var confirmation = detail.GetProperty("paymentConfirmation");
        confirmation.GetProperty("status").GetString().Should().Be("UNVERIFIED");
        confirmation.GetProperty("reference").ValueKind.Should().Be(JsonValueKind.Null);
        (await CountAsync($"SELECT count(*) FROM invoice_payment_confirmations WHERE company_id = '{tenant.CompanyId}'")).Should().Be(0);
    }

    [IntegrationFact]
    public async Task Confirm_Change_And_Reset_Should_Keep_History_And_Write_Audit_Logs()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Pay History");
        var token = await tenant.LoginAsync(client);
        var id = await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT);

        (await PutAsync(client, token, new[] { id }, "CONFIRMED_NON_CASH", "UNC-001", "2026-12-01", "Chuyển khoản qua ngân hàng")).StatusCode.Should().Be(HttpStatusCode.OK);
        var confirmed = (await GetDetailAsync(client, token, id)).GetProperty("paymentConfirmation");
        confirmed.GetProperty("status").GetString().Should().Be("CONFIRMED_NON_CASH");
        confirmed.GetProperty("reference").GetString().Should().Be("UNC-001");
        confirmed.GetProperty("paymentDate").GetString().Should().Be("2026-12-01");
        confirmed.GetProperty("confirmedByName").GetString().Should().NotBeNullOrWhiteSpace();

        (await PutAsync(client, token, new[] { id }, "CONFIRMED_CASH", null, null, "Trả tiền mặt")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GetDetailAsync(client, token, id)).GetProperty("paymentConfirmation").GetProperty("status").GetString().Should().Be("CONFIRMED_CASH");

        (await PutAsync(client, token, new[] { id }, "UNVERIFIED", null, null, null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GetDetailAsync(client, token, id)).GetProperty("paymentConfirmation").GetProperty("status").GetString().Should().Be("UNVERIFIED");

        (await CountAsync($"SELECT count(*) FROM invoice_payment_confirmations WHERE invoice_id = '{id}'")).Should().Be(2);
        (await CountAsync($"SELECT count(*) FROM invoice_payment_confirmations WHERE invoice_id = '{id}' AND deleted = false")).Should().Be(0);
        var transitions = await StringsAsync($"""
            SELECT (payload_json->>'before') || '>' || (payload_json->>'after') FROM audit_logs
            WHERE company_id = '{tenant.CompanyId}' AND action = 'PAYMENT_CONFIRM' AND entity_id = '{id}' ORDER BY id
            """);
        transitions.Should().Equal("UNVERIFIED>CONFIRMED_NON_CASH", "CONFIRMED_NON_CASH>CONFIRMED_CASH", "CONFIRMED_CASH>UNVERIFIED");
        (await CountAsync($"SELECT count(*) FROM invoices WHERE id = '{id}' AND updated_date IS NOT NULL")).Should().Be(0);
    }

    [IntegrationFact]
    public async Task Batch_Should_Confirm_Every_Invoice_With_One_Audit_Row_Each()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Pay Batch");
        var (_, adminEmail) = await tenant.AddUserAsync(UserRole.ADMIN);
        var token = await UploadTestTenant.LoginAsync(client, adminEmail);
        var ids = new[]
        {
            await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT),
            await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT),
            await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT)
        };

        using var response = await PutAsync(client, token, ids, "CONFIRMED_NON_CASH", "UNC-SPLIT", "2026-12-02", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await CountAsync($"SELECT count(*) FROM invoice_payment_confirmations WHERE company_id = '{tenant.CompanyId}' AND deleted = false AND status = 'CONFIRMED_NON_CASH'")).Should().Be(3);
        (await CountAsync($"SELECT count(*) FROM audit_logs WHERE company_id = '{tenant.CompanyId}' AND action = 'PAYMENT_CONFIRM'")).Should().Be(3);
    }

    [IntegrationTheory]
    [InlineData("output")]
    [InlineData("deleted")]
    [InlineData("foreign")]
    [InlineData("missing")]
    public async Task Batch_With_One_Unacceptable_Invoice_Should_Save_Nothing(string kind)
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Pay Atomic");
        await using var other = await UploadTestTenant.CreateAsync(_factory, "Pay Other");
        var token = await tenant.LoginAsync(client);
        var good = await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT);
        var bad = kind switch
        {
            "output" => await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.OUTPUT),
            "deleted" => await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT, deleted: true),
            "foreign" => await AddInvoiceAsync(other.CompanyId, InvoiceDirection.INPUT),
            _ => Guid.NewGuid()
        };

        using var response = await PutAsync(client, token, new[] { good, bad }, "CONFIRMED_NON_CASH", "UNC-002", "2026-12-01", null);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(kind == "output" ? HttpStatusCode.BadRequest : HttpStatusCode.NotFound, body);
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("errorCode").GetString().Should()
            .Be(kind == "output" ? "PAYMENT_CONFIRMATION_OUTPUT_INVOICE" : "PAYMENT_CONFIRMATION_INVOICE_NOT_FOUND");
        (await CountAsync("SELECT count(*) FROM invoice_payment_confirmations WHERE invoice_id IN ('" + good + "', '" + bad + "')")).Should().Be(0);
        (await CountAsync($"SELECT count(*) FROM audit_logs WHERE company_id = '{tenant.CompanyId}' AND action = 'PAYMENT_CONFIRM'")).Should().Be(0);
    }

    [IntegrationFact]
    public async Task Concurrent_Confirmations_Should_Leave_One_Active_Row_And_Never_Fail_With_500()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Pay Race");
        var token = await tenant.LoginAsync(client);
        var id = await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(n =>
            PutAsync(client, token, new[] { id }, n % 2 == 0 ? "CONFIRMED_NON_CASH" : "CONFIRMED_CASH", $"UNC-{n}", "2026-12-01", null)));

        foreach (var response in responses)
        {
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().BeOneOf(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, body);
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                body.Should().Contain("PAYMENT_CONFIRMATION_CONFLICT");
            }

            response.Dispose();
        }

        responses.Should().Contain(r => r.StatusCode == HttpStatusCode.OK);
        (await CountAsync($"SELECT count(*) FROM invoice_payment_confirmations WHERE invoice_id = '{id}' AND deleted = false")).Should().Be(1);
    }

    [IntegrationFact]
    public async Task Future_Payment_Date_Should_Be_Rejected()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Pay Future");
        var token = await tenant.LoginAsync(client);
        var id = await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT);
        var tomorrow = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime).AddDays(1);

        using var response = await PutAsync(client, token, new[] { id }, "CONFIRMED_NON_CASH", "UNC-003", tomorrow.ToString("yyyy-MM-dd"), null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("PAYMENT_DATE_IN_FUTURE");
    }

    [IntegrationFact]
    public async Task Owner_Should_Be_Forbidden_And_See_Masked_Reference_And_Note()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Pay Owner");
        var accountantToken = await tenant.LoginAsync(client);
        var (_, ownerEmail) = await tenant.AddUserAsync(UserRole.OWNER);
        var ownerToken = await UploadTestTenant.LoginAsync(client, ownerEmail);
        var id = await AddInvoiceAsync(tenant.CompanyId, InvoiceDirection.INPUT);
        (await PutAsync(client, accountantToken, new[] { id }, "CONFIRMED_NON_CASH", "TK 0123456789012", "2026-12-01", "CCCD 001203004005")).StatusCode
            .Should().Be(HttpStatusCode.OK);

        using var forbidden = await PutAsync(client, ownerToken, new[] { id }, "CONFIRMED_CASH", null, null, null);
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var ownerView = (await GetDetailAsync(client, ownerToken, id)).GetProperty("paymentConfirmation");
        ownerView.GetProperty("reference").GetString().Should().Be("TK *********9012");
        ownerView.GetProperty("note").GetString().Should().Be("CCCD ********4005");
        var accountantView = (await GetDetailAsync(client, accountantToken, id)).GetProperty("paymentConfirmation");
        accountantView.GetProperty("reference").GetString().Should().Be("TK 0123456789012");
    }

    [IntegrationFact]
    public async Task Vat_Method_Should_Default_To_Unconfirmed_Deduction_And_Survive_An_Older_Client()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Vat Method");
        var (_, adminEmail) = await tenant.AddUserAsync(UserRole.ADMIN);
        var token = await UploadTestTenant.LoginAsync(client, adminEmail);

        var initial = (await SendAsync(client, token, HttpMethod.Get, "/api/v1/admin/company", null)).GetProperty("settings");
        initial.GetProperty("vatMethod").GetString().Should().Be("DEDUCTION");
        initial.GetProperty("vatMethodConfigured").GetBoolean().Should().BeFalse();

        var chosen = (await SendAsync(client, token, HttpMethod.Put, "/api/v1/admin/company", CompanyBody(new { roundingTolerance = 1, priceSpikeThresholdPct = 30, certExpiryAlertDays = new[] { 30 }, maskSensitiveFieldsForOwner = true, vatMethod = "DIRECT" })))
            .GetProperty("settings");
        chosen.GetProperty("vatMethod").GetString().Should().Be("DIRECT");
        chosen.GetProperty("vatMethodConfigured").GetBoolean().Should().BeTrue();

        var older = (await SendAsync(client, token, HttpMethod.Put, "/api/v1/admin/company", CompanyBody(new { roundingTolerance = 2, priceSpikeThresholdPct = 20, certExpiryAlertDays = new[] { 14 }, maskSensitiveFieldsForOwner = true })))
            .GetProperty("settings");
        older.GetProperty("vatMethod").GetString().Should().Be("DIRECT");
        older.GetProperty("roundingTolerance").GetDecimal().Should().Be(2m);
        (await StringsAsync($"SELECT settings_json->>'vatMethod' FROM companies WHERE id = '{tenant.CompanyId}'")).Should().Equal("DIRECT");

        using var invalid = new HttpRequestMessage(HttpMethod.Put, "/api/v1/admin/company")
        {
            Content = JsonContent.Create(CompanyBody(new { roundingTolerance = 1, priceSpikeThresholdPct = 30, certExpiryAlertDays = new[] { 30 }, maskSensitiveFieldsForOwner = true, vatMethod = "1" }))
        };
        invalid.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var invalidResponse = await client.SendAsync(invalid);
        invalidResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StringsAsync($"SELECT settings_json->>'vatMethod' FROM companies WHERE id = '{tenant.CompanyId}'")).Should().Equal("DIRECT");
    }

    [IntegrationFact]
    public async Task Migration_Should_Create_The_Table_Without_Foreign_Keys_Or_Touching_Existing_Rows()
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
                INSERT INTO companies (id, name, tax_code, settings_json) VALUES ('11111111-1111-1111-1111-111111111111', 'Old Co', '0100000001', '{{"roundingTolerance": 2, "cashlessThresholdVnd": 7000000}}');
                INSERT INTO invoices (id, company_id, direction, template_code, serial_code, invoice_number, issue_date, seller_tax_code, seller_name, total_amount, audit_status, payment_method)
                VALUES ('22222222-2222-2222-2222-222222222222', '11111111-1111-1111-1111-111111111111', 'INPUT', '1', 'C26TAA', '00000001', '2026-03-06', '0100000002', 'Old Seller', 5000000, 'WARNING', 'CK');
                """);
            var before = await db.Database.SqlQueryRaw<string>("""
                SELECT to_jsonb(i)::text AS "Value" FROM invoices i UNION ALL SELECT to_jsonb(c)::text FROM companies c
                """).ToListAsync();

            await db.Database.MigrateAsync();

            (await db.Database.SqlQueryRaw<string>("""
                SELECT to_jsonb(i)::text AS "Value" FROM invoices i UNION ALL SELECT to_jsonb(c)::text FROM companies c
                """).ToListAsync()).Should().Equal(before);
            (await db.Database.SqlQueryRaw<int>("""
                SELECT count(*)::int AS "Value" FROM information_schema.table_constraints
                WHERE table_name = 'invoice_payment_confirmations' AND constraint_type = 'FOREIGN KEY'
                """).SingleAsync()).Should().Be(0);
            (await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM invoice_payment_confirmations").SingleAsync()).Should().Be(0);
            var act = () => db.Database.ExecuteSqlRawAsync("""
                INSERT INTO invoice_payment_confirmations (company_id, invoice_id, status) VALUES ('11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222222', 'UNVERIFIED')
                """);
            await act.Should().ThrowAsync<PostgresException>().Where(e => e.SqlState == PostgresErrorCodes.CheckViolation);
        }
        finally
        {
            if (db.Database.GetDbConnection().Database.StartsWith(TemporaryDatabasePrefix, StringComparison.Ordinal))
            {
                await db.Database.EnsureDeletedAsync();
            }
        }
    }

    private static object CompanyBody(object settings) => new { name = "Vat Method Co", taxCode = "0105555555", settings };

    private async Task<Guid> AddInvoiceAsync(Guid companyId, InvoiceDirection direction, bool deleted = false)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var invoice = new Invoice
        {
            CompanyId = companyId,
            Direction = direction,
            TemplateCode = "1",
            SerialCode = "C26TPC",
            InvoiceNumber = Random.Shared.Next(1, 99_999_999).ToString("D8"),
            IssueDate = new DateOnly(2026, 11, 20),
            SellerTaxCode = "0109999991",
            SellerName = "Nhà cung cấp hư cấu",
            CurrencyCode = "VND",
            TotalBeforeTax = 10_000_000m,
            TotalVat = 1_000_000m,
            TotalAmount = 11_000_000m,
            PaymentMethod = "CK",
            AuditStatus = AuditStatus.VERIFIED
        };
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync();
        if (deleted)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE invoices SET deleted = true, deleted_reason = 'test' WHERE id = {invoice.Id}");
        }

        return invoice.Id;
    }

    private static async Task<HttpResponseMessage> PutAsync(
        HttpClient client,
        string token,
        IReadOnlyList<Guid> ids,
        string status,
        string? reference,
        string? paymentDate,
        string? note)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, Endpoint)
        {
            Content = JsonContent.Create(new { invoiceIds = ids, status, reference, paymentDate, note })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> GetDetailAsync(HttpClient client, string token, Guid id) =>
        await SendAsync(client, token, HttpMethod.Get, $"/api/v1/invoices/{id}", null);

    private static async Task<JsonElement> SendAsync(HttpClient client, string token, HttpMethod method, string url, object? body)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private async Task<List<string>> StringsAsync(string sql)
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    private async Task<NpgsqlConnection> OpenAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var connection = new NpgsqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();
        return connection;
    }
}
