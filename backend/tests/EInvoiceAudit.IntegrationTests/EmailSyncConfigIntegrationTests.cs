using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EInvoiceAudit.IntegrationTests;

public sealed class EmailSyncApiFactory : ApiWebApplicationFactory
{
    public RecordingImapClient Imap { get; } = new();
    public CapturingLoggerProvider Logs { get; } = new();

    private readonly string _credentialKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration() =>
        new Dictionary<string, string?> { ["EMAIL_CREDENTIAL_KEY"] = _credentialKey };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IImapMailboxClient>(Imap);
            services.AddSingleton<ILoggerProvider>(Logs);
        });
    }
}

public sealed class EmailSyncNoKeyApiFactory : ApiWebApplicationFactory
{
    protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration() =>
        new Dictionary<string, string?> { ["EMAIL_CREDENTIAL_KEY"] = "" };
}

public sealed class RecordingImapClient : IImapMailboxClient
{
    public ConcurrentQueue<ImapConnectionSettings> Calls { get; } = new();

    public Task<ImapConnectionTestResult> TestConnectionAsync(ImapConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        Calls.Enqueue(settings);
        return Task.FromResult(settings.Password.EndsWith("-sai", StringComparison.Ordinal)
            ? new ImapConnectionTestResult(ImapFailure.AUTHENTICATION_FAILED, null)
            : new ImapConnectionTestResult(ImapFailure.NONE, 7));
    }

    public Task<IImapMailboxSession> OpenSessionAsync(ImapConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        Calls.Enqueue(settings);
        return Task.FromException<IImapMailboxSession>(new ImapSessionException(ImapFailure.CONNECTION_FAILED));
    }
}

public sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<string> Messages { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public void Dispose()
    {
    }

    private sealed class Logger : ILogger
    {
        private readonly CapturingLoggerProvider _owner;

        public Logger(CapturingLoggerProvider owner) => _owner = owner;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _owner.Messages.Enqueue(formatter(state, exception) + " " + exception);
    }
}

public class EmailSyncConfigIntegrationTests : IClassFixture<EmailSyncApiFactory>, IClassFixture<EmailSyncNoKeyApiFactory>
{
    private const string Endpoint = "/api/v1/admin/email-sync";

    private readonly EmailSyncApiFactory _factory;
    private readonly EmailSyncNoKeyApiFactory _noKeyFactory;

    public EmailSyncConfigIntegrationTests(EmailSyncApiFactory factory, EmailSyncNoKeyApiFactory noKeyFactory)
    {
        _factory = factory;
        _noKeyFactory = noKeyFactory;
    }

    [IntegrationFact]
    public async Task Password_Should_Only_Be_Stored_Encrypted_And_Never_Leave_The_Server()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Mail Secret");
        var token = await AdminTokenAsync(tenant, client);
        var password = "MatKhauUngDung-" + Guid.NewGuid().ToString("N");

        var empty = await SendAsync(client, token, HttpMethod.Get, Endpoint);
        empty.GetProperty("configured").GetBoolean().Should().BeFalse();
        empty.GetProperty("credentialStoreReady").GetBoolean().Should().BeTrue();

        await ExpectProblemAsync(client, token, HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 993, "hoadon@vi-du.test", null), HttpStatusCode.BadRequest, "EMAIL_SYNC_PASSWORD_REQUIRED");

        var saved = await SendRawAsync(client, token, HttpMethod.Put, Endpoint, Body("IMAP.Vi-Du.test", 993, "hoadon@vi-du.test", password));
        saved.StatusCode.Should().Be(HttpStatusCode.OK);
        var savedJson = await saved.Content.ReadAsStringAsync();
        savedJson.Should().NotContain(password).And.NotContain("v1.");
        using (var doc = JsonDocument.Parse(savedJson))
        {
            doc.RootElement.GetProperty("hasPassword").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("passwordNeedsReentry").GetBoolean().Should().BeFalse();
            doc.RootElement.GetProperty("host").GetString().Should().Be("imap.vi-du.test");
            doc.RootElement.TryGetProperty("password", out _).Should().BeFalse();
            doc.RootElement.TryGetProperty("passwordCiphertext", out _).Should().BeFalse();
        }

        var first = await ReadSecretAsync(tenant.CompanyId);
        first.Ciphertext.Should().StartWith("v1.").And.NotContain(password);
        ContainsBytes(Convert.FromBase64String(first.Ciphertext[3..]), System.Text.Encoding.UTF8.GetBytes(password)).Should().BeFalse();
        first.KeyId.Should().StartWith("k1-");

        (await SendRawAsync(client, token, HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 993, "hoadon@vi-du.test", password))).StatusCode.Should().Be(HttpStatusCode.OK);
        var second = await ReadSecretAsync(tenant.CompanyId);
        second.Ciphertext.Should().NotBe(first.Ciphertext);

        (await SendRawAsync(client, token, HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 993, "hoadon@vi-du.test", null, folder: "HoaDon"))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadSecretAsync(tenant.CompanyId)).Ciphertext.Should().Be(second.Ciphertext);

        var tested = await SendAsync(client, token, HttpMethod.Post, Endpoint + "/test-connection", Body("imap.vi-du.test", 993, "hoadon@vi-du.test", null, folder: "HoaDon"));
        tested.GetProperty("success").GetBoolean().Should().BeTrue();
        tested.GetProperty("messageCount").GetInt32().Should().Be(7);
        _factory.Imap.Calls.Should().Contain(c => c.Host == "imap.vi-du.test" && c.Username == "hoadon@vi-du.test" && c.Password == password && c.Folder == "HoaDon");

        var wrong = await SendAsync(client, token, HttpMethod.Post, Endpoint + "/test-connection", Body("imap.vi-du.test", 993, "hoadon@vi-du.test", password + "-sai"));
        wrong.GetProperty("success").GetBoolean().Should().BeFalse();
        wrong.GetProperty("errorCode").GetString().Should().Be("EMAIL_IMAP_AUTH_FAILED");

        var payloads = await AuditPayloadsAsync(tenant.CompanyId);
        payloads.Should().HaveCount(5);
        payloads.Should().OnlyContain(p => !p.Contains(password) && !p.Contains(second.Ciphertext) && !p.Contains(first.Ciphertext));
        _factory.Logs.Messages.Should().NotContain(m => m.Contains(password));
    }

    [IntegrationFact]
    public async Task Changing_The_Server_Or_Account_Should_Require_The_Password_Again()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Mail Endpoint");
        var token = await AdminTokenAsync(tenant, client);
        (await SendRawAsync(client, token, HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 993, "hoadon@vi-du.test", "MatKhau-1"))).StatusCode.Should().Be(HttpStatusCode.OK);
        var calls = _factory.Imap.Calls.Count;

        foreach (var (host, port, user) in new[] { ("imap.ke-gian.test", 993, "hoadon@vi-du.test"), ("imap.vi-du.test", 1993, "hoadon@vi-du.test"), ("imap.vi-du.test", 993, "khac@vi-du.test") })
        {
            await ExpectProblemAsync(client, token, HttpMethod.Put, Endpoint, Body(host, port, user, null), HttpStatusCode.BadRequest, "EMAIL_SYNC_PASSWORD_REQUIRED");
            await ExpectProblemAsync(client, token, HttpMethod.Post, Endpoint + "/test-connection", Body(host, port, user, null), HttpStatusCode.BadRequest, "EMAIL_SYNC_PASSWORD_REQUIRED");
        }

        _factory.Imap.Calls.Count.Should().Be(calls);
        var row = await SendAsync(client, token, HttpMethod.Get, Endpoint);
        row.GetProperty("host").GetString().Should().Be("imap.vi-du.test");
        row.GetProperty("username").GetString().Should().Be("hoadon@vi-du.test");

        await ExpectProblemAsync(client, token, HttpMethod.Put, Endpoint, Body("http://imap.vi-du.test", 993, "hoadon@vi-du.test", "x"), HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        await ExpectProblemAsync(client, token, HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 0, "hoadon@vi-du.test", "x"), HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        await ExpectProblemAsync(client, token, HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 993, "hoadon@vi-du.test", "x", interval: 1), HttpStatusCode.BadRequest, "VALIDATION_ERROR");
    }

    [IntegrationFact]
    public async Task A_Ciphertext_Copied_To_Another_Company_Should_Not_Decrypt()
    {
        using var client = _factory.CreateClient();
        await using var source = await UploadTestTenant.CreateAsync(_factory, "Mail Source");
        await using var target = await UploadTestTenant.CreateAsync(_factory, "Mail Target");
        var sourceToken = await AdminTokenAsync(source, client);
        var targetToken = await AdminTokenAsync(target, client);
        (await SendRawAsync(client, sourceToken, HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 993, "a@vi-du.test", "MatKhau-Nguon"))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendRawAsync(client, targetToken, HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 993, "a@vi-du.test", "MatKhau-Dich"))).StatusCode.Should().Be(HttpStatusCode.OK);

        var stolen = await ReadSecretAsync(source.CompanyId);
        await ExecuteAsync($"UPDATE email_sync_configs SET password_ciphertext = '{stolen.Ciphertext}', password_key_id = '{stolen.KeyId}' WHERE company_id = '{target.CompanyId}'");

        (await SendAsync(client, targetToken, HttpMethod.Get, Endpoint)).GetProperty("passwordNeedsReentry").GetBoolean().Should().BeTrue();
        await ExpectProblemAsync(client, targetToken, HttpMethod.Post, Endpoint + "/test-connection", Body("imap.vi-du.test", 993, "a@vi-du.test", null), HttpStatusCode.Conflict, "EMAIL_SYNC_PASSWORD_REENTRY_REQUIRED");
        await ExpectProblemAsync(client, targetToken, HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 993, "a@vi-du.test", null, enabled: true), HttpStatusCode.Conflict, "EMAIL_SYNC_PASSWORD_REENTRY_REQUIRED");
        _factory.Imap.Calls.Should().NotContain(c => c.Password == "MatKhau-Nguon");

        await ExecuteAsync($"UPDATE email_sync_configs SET password_key_id = 'k1-0000000000000000' WHERE company_id = '{source.CompanyId}'");
        (await SendAsync(client, sourceToken, HttpMethod.Get, Endpoint)).GetProperty("passwordNeedsReentry").GetBoolean().Should().BeTrue();

        (await SendRawAsync(client, targetToken, HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 993, "a@vi-du.test", "MatKhau-Moi", enabled: true))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(client, targetToken, HttpMethod.Get, Endpoint)).GetProperty("passwordNeedsReentry").GetBoolean().Should().BeFalse();
    }

    [IntegrationFact]
    public async Task Delete_Should_Soft_Delete_And_Wipe_The_Ciphertext()
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Mail Delete");
        var token = await AdminTokenAsync(tenant, client);
        (await SendRawAsync(client, token, HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 993, "a@vi-du.test", "MatKhau-Xoa", enabled: true))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await SendRawAsync(client, token, HttpMethod.Delete, Endpoint, null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var rows = await QueryAsync($"SELECT deleted::text, coalesce(password_ciphertext, 'NULL'), coalesce(password_key_id, 'NULL'), is_enabled::text FROM email_sync_configs WHERE company_id = '{tenant.CompanyId}'");
        rows.Should().ContainSingle().Which.Should().Equal("true", "NULL", "NULL", "false");
        (await SendAsync(client, token, HttpMethod.Get, Endpoint)).GetProperty("configured").GetBoolean().Should().BeFalse();
        await ExpectProblemAsync(client, token, HttpMethod.Delete, Endpoint, null, HttpStatusCode.NotFound, "EMAIL_SYNC_NOT_CONFIGURED");

        (await SendRawAsync(client, token, HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 993, "a@vi-du.test", "MatKhau-Lai"))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await QueryAsync($"SELECT deleted::text FROM email_sync_configs WHERE company_id = '{tenant.CompanyId}' ORDER BY created_date")).Select(r => r[0]).Should().Equal("true", "false");
    }

    [IntegrationTheory]
    [InlineData(UserRole.ACCOUNTANT)]
    [InlineData(UserRole.OWNER)]
    public async Task Only_Admins_Should_Reach_The_Mailbox_Settings(UserRole role)
    {
        using var client = _factory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Mail Role " + role);
        var (_, email) = await tenant.AddUserAsync(role);
        var token = await UploadTestTenant.LoginAsync(client, email);

        foreach (var (method, path, body) in new[]
        {
            (HttpMethod.Get, Endpoint, (object?)null),
            (HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 993, "a@vi-du.test", "MatKhau")),
            (HttpMethod.Delete, Endpoint, null),
            (HttpMethod.Post, Endpoint + "/test-connection", Body("imap.vi-du.test", 993, "a@vi-du.test", "MatKhau"))
        })
        {
            (await SendRawAsync(client, token, method, path, body)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        (await QueryAsync($"SELECT id::text FROM email_sync_configs WHERE company_id = '{tenant.CompanyId}'")).Should().BeEmpty();
    }

    [IntegrationFact]
    public async Task Without_A_Key_The_App_Should_Run_And_Refuse_To_Store_Passwords()
    {
        using var client = _noKeyFactory.CreateClient();
        await using var tenant = await UploadTestTenant.CreateAsync(_noKeyFactory, "Mail No Key");
        var token = await AdminTokenAsync(tenant, client);

        var status = await SendAsync(client, token, HttpMethod.Get, Endpoint);
        status.GetProperty("credentialStoreReady").GetBoolean().Should().BeFalse();
        status.GetProperty("credentialStoreIssue").GetString().Should().Be("KEY_MISSING");

        await ExpectProblemAsync(client, token, HttpMethod.Put, Endpoint, Body("imap.vi-du.test", 993, "a@vi-du.test", "MatKhau-KhongKhoa"), HttpStatusCode.ServiceUnavailable, "EMAIL_CREDENTIAL_KEY_NOT_CONFIGURED");
        (await QueryAsync($"SELECT id::text FROM email_sync_configs WHERE company_id = '{tenant.CompanyId}'")).Should().BeEmpty();
        (await SendRawAsync(client, token, HttpMethod.Get, "/api/v1/admin/company", null)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static bool ContainsBytes(byte[] haystack, byte[] needle) =>
        haystack.AsSpan().IndexOf(needle) >= 0;

    private static object Body(string host, int port, string username, string? password, string folder = "INBOX", int interval = 30, bool enabled = false) =>
        new { host, port, username, password, folder, syncFromDate = "2026-12-01", intervalMinutes = interval, isEnabled = enabled };

    private static async Task<string> AdminTokenAsync(UploadTestTenant tenant, HttpClient client)
    {
        var (_, email) = await tenant.AddUserAsync(UserRole.ADMIN);
        return await UploadTestTenant.LoginAsync(client, email);
    }

    internal static async Task<HttpResponseMessage> SendRawAsync(HttpClient client, string token, HttpMethod method, string path, object? body)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    internal static async Task<JsonElement> SendAsync(HttpClient client, string token, HttpMethod method, string path, object? body = null)
    {
        var response = await SendRawAsync(client, token, method, path, body);
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    internal static async Task ExpectProblemAsync(HttpClient client, string token, HttpMethod method, string path, object? body, HttpStatusCode status, string errorCode)
    {
        var response = await SendRawAsync(client, token, method, path, body);
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, text);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        JsonDocument.Parse(text).RootElement.GetProperty("errorCode").GetString().Should().Be(errorCode);
    }

    private async Task<(string Ciphertext, string KeyId)> ReadSecretAsync(Guid companyId)
    {
        var rows = await QueryAsync($"SELECT password_ciphertext, password_key_id FROM email_sync_configs WHERE company_id = '{companyId}' AND deleted = FALSE");
        rows.Should().ContainSingle();
        return (rows[0][0], rows[0][1]);
    }

    private Task<List<string>> AuditPayloadsAsync(Guid companyId) =>
        QueryAsync($"SELECT coalesce(payload_json::text, '') FROM audit_logs WHERE company_id = '{companyId}' AND entity_type = 'EmailSyncConfig' ORDER BY created_at")
            .ContinueWith(t => t.Result.Select(r => r[0]).ToList());

    private async Task ExecuteAsync(string sql)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlRawAsync(sql);
    }

    private async Task<List<string[]>> QueryAsync(string sql)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var connection = db.Database.GetDbConnection();
        await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string[]>();
            while (await reader.ReadAsync())
            {
                rows.Add(Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetValue(i).ToString()!).ToArray());
            }

            return rows;
        }
        finally
        {
            await connection.CloseAsync();
        }
    }
}
