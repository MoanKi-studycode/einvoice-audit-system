using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Features.EmailSync;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace EInvoiceAudit.IntegrationTests;

public sealed class FakeImapServer : IImapMailboxClient
{
    private readonly ConcurrentDictionary<string, FakeMailbox> _mailboxes = new();

    public ConcurrentQueue<string> PasswordsSeen { get; } = new();

    public FakeMailbox For(string username) => _mailboxes.GetOrAdd(username, _ => new FakeMailbox());

    public Task<ImapConnectionTestResult> TestConnectionAsync(ImapConnectionSettings settings, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ImapConnectionTestResult(ImapFailure.NONE, For(settings.Username).Count));

    public Task<IImapMailboxSession> OpenSessionAsync(ImapConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        PasswordsSeen.Enqueue(settings.Password);
        var mailbox = For(settings.Username);
        if (mailbox.OpenFailure != ImapFailure.NONE)
        {
            return Task.FromException<IImapMailboxSession>(new ImapSessionException(mailbox.OpenFailure));
        }

        return Task.FromResult<IImapMailboxSession>(new Session(mailbox));
    }

    public sealed class FakeMailbox
    {
        private readonly ConcurrentDictionary<long, (ImapMessageInfo Info, byte[] Raw)> _messages = new();

        public long UidValidity { get; set; } = 1001;
        public ImapFailure OpenFailure { get; set; } = ImapFailure.NONE;
        public int? DisconnectAfterFetches { get; set; }
        public SemaphoreSlim? FetchGate { get; set; }
        public ConcurrentQueue<long> Fetched { get; } = new();
        public int Count => _messages.Count;

        public void Add(long uid, MimeMessage message, long? declaredSize = null)
        {
            using var buffer = new MemoryStream();
            message.WriteTo(buffer);
            var raw = buffer.ToArray();
            _messages[uid] = (new ImapMessageInfo(
                uid,
                declaredSize ?? raw.Length,
                message.MessageId,
                message.From.Mailboxes.FirstOrDefault()?.Address,
                message.Subject,
                message.Date), raw);
        }

        public IReadOnlyList<ImapMessageInfo> List() => _messages.Values.Select(v => v.Info).OrderBy(i => i.Uid).ToList();

        public byte[] Raw(long uid) => _messages[uid].Raw;
    }

    private sealed class Session : IImapMailboxSession
    {
        private readonly FakeMailbox _mailbox;
        private int _fetches;

        public Session(FakeMailbox mailbox) => _mailbox = mailbox;

        public long UidValidity => _mailbox.UidValidity;

        public Task<IReadOnlyList<ImapMessageInfo>> ListSinceAsync(DateOnly since, CancellationToken cancellationToken = default) =>
            Task.FromResult(_mailbox.List());

        public async Task<byte[]> FetchRawAsync(long uid, long maxBytes, CancellationToken cancellationToken = default)
        {
            if (_mailbox.FetchGate is { } gate)
            {
                await gate.WaitAsync(cancellationToken);
                gate.Release();
            }

            if (_mailbox.DisconnectAfterFetches is { } limit && _fetches >= limit)
            {
                throw new ImapSessionException(ImapFailure.CONNECTION_FAILED);
            }

            _fetches++;
            _mailbox.Fetched.Enqueue(uid);
            var raw = _mailbox.Raw(uid);
            if (raw.Length > maxBytes)
            {
                throw new InvalidDataException("too large");
            }

            return raw;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class EmailSyncWorkerApiFactory : ApiWebApplicationFactory
{
    public FakeImapServer Imap { get; } = new();
    public CapturingLoggerProvider Logs { get; } = new();

    private readonly string _credentialKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    protected override bool RunsEmailSyncWorker => true;

    protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration() =>
        new Dictionary<string, string?>
        {
            ["EMAIL_CREDENTIAL_KEY"] = _credentialKey,
            ["EMAIL_SYNC_MAX_MESSAGE_MB"] = "2"
        };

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

public class EmailSyncWorkerIntegrationTests : IClassFixture<EmailSyncWorkerApiFactory>
{
    private const string AdminEndpoint = "/api/v1/admin/email-sync";
    private const string SellerTaxCode = "0312345999";
    private const string SellerName = "CÔNG TY TNHH THƯ ĐIỆN TỬ GIẢ LẬP";
    private const string BuyerTaxCode = "0105555555";

    private readonly EmailSyncWorkerApiFactory _factory;

    public EmailSyncWorkerIntegrationTests(EmailSyncWorkerApiFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Sync_Should_Import_Valid_Invoices_Block_Malicious_Files_And_Never_Duplicate_On_Rerun()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Mail Import", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var (username, password) = await ConfigureMailboxAsync(tenant, client);
        var mailbox = _factory.Imap.For(username);
        mailbox.Add(11, Mail("hd-1@vi-du.test", "Hóa đơn 00008101", ("00008101.xml", Xml("00008101")), ("00008101.pdf", Pdf("00008101"))));
        mailbox.Add(12, Mail("thu-thuong@vi-du.test", "Thư thường không đính kèm"));
        mailbox.Add(13, Mail("zip-slip@vi-du.test", "Gói nén độc hại", ("hoa-don.zip", ZipFactory.Create(("../../thoat-ra.xml", Xml("00008102"))))));
        mailbox.Add(14, Mail("html@vi-du.test", "PDF giả", ("hoa-don.pdf", Encoding.UTF8.GetBytes("<html><body>khong phai pdf</body></html>"))));
        mailbox.Add(15, Mail("hd-1@vi-du.test", "Gửi lại hóa đơn 00008101", ("ban-sao.xml", Xml("00008101"))));
        mailbox.Add(16, Mail("word@vi-du.test", "Tệp không hỗ trợ", ("ghi-chu.docx", new byte[] { 1, 2, 3 })));
        var token = await tenant.LoginAsync(client);

        var first = await RunAndWaitAsync(client, token);

        first.GetProperty("log").GetProperty("status").GetString().Should().Be("PARTIAL");
        first.GetProperty("log").GetProperty("messagesScanned").GetInt32().Should().Be(6);
        first.GetProperty("log").GetProperty("filesImported").GetInt32().Should().Be(2);
        first.GetProperty("log").GetProperty("messagesWithoutAttachments").GetInt32().Should().Be(2);
        first.GetProperty("log").GetProperty("filesIgnored").GetInt32().Should().Be(1);
        var statuses = MessageStatuses(first);
        statuses[11].Should().Be("IMPORTED");
        statuses[12].Should().Be("NO_ATTACHMENTS");
        statuses[13].Should().Be("REJECTED");
        statuses[14].Should().Be("REJECTED");
        statuses[15].Should().Be("DUPLICATE");
        statuses[16].Should().Be("NO_ATTACHMENTS");
        MessageErrorCodes(first)[13].Should().StartWith("ZIP_");
        var message11 = first.GetProperty("messages").EnumerateArray().Single(m => m.GetProperty("uid").GetInt64() == 11);
        message11.GetProperty("sender").GetString().Should().Be("ke-toan@nha-cung-cap.test");
        message11.GetProperty("subject").GetString().Should().Be("Hóa đơn 00008101");

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var invoices = await db.Invoices.IgnoreQueryFilters().Where(i => i.CompanyId == tenant.CompanyId).ToListAsync();
            invoices.Should().ContainSingle();
            invoices[0].Direction.Should().Be(InvoiceDirection.INPUT);
            invoices[0].AuditStatus.Should().NotBe(AuditStatus.PENDING_XML);
            var checks = await db.AuditChecks.Where(c => c.InvoiceId == invoices[0].Id).Select(c => c.CheckCode).Distinct().CountAsync();
            checks.Should().BeGreaterThanOrEqualTo(5);
            var files = await db.InvoiceFiles.IgnoreQueryFilters().Where(f => f.InvoiceId == invoices[0].Id).CountAsync();
            files.Should().Be(2);
            var system = await db.Users.IgnoreQueryFilters().SingleAsync(u => u.CompanyId == tenant.CompanyId && u.IsSystemAccount);
            system.IsActive.Should().BeFalse();
            system.Role.Should().Be(UserRole.ACCOUNTANT);
            invoices[0].CreatedUser.Should().Be(system.Id);
            var securityLogs = await db.AuditLogs.Where(a => a.CompanyId == tenant.CompanyId && a.Action == "SECURITY_REJECTED").CountAsync();
            securityLogs.Should().BeGreaterThan(0);
        }

        var second = await RunAndWaitAsync(client, token);

        second.GetProperty("log").GetProperty("status").GetString().Should().Be("SUCCEEDED");
        second.GetProperty("log").GetProperty("messagesScanned").GetInt32().Should().Be(0);
        second.GetProperty("messages").GetArrayLength().Should().Be(0);
        mailbox.Fetched.Count(uid => uid == 11).Should().Be(1);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Invoices.IgnoreQueryFilters().CountAsync(i => i.CompanyId == tenant.CompanyId)).Should().Be(1);
            (await db.EmailSyncMessages.CountAsync(m => m.CompanyId == tenant.CompanyId)).Should().Be(6);
        }

        await AssertPasswordNeverLeakedAsync(tenant.CompanyId, password);
    }

    [IntegrationFact]
    public async Task UidValidity_Change_Should_Rescan_Without_Creating_Duplicate_Invoices()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Mail Uidvalidity", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var (username, _) = await ConfigureMailboxAsync(tenant, client);
        var mailbox = _factory.Imap.For(username);
        mailbox.Add(5, Mail("uv@vi-du.test", "Hóa đơn 00008201", ("00008201.xml", Xml("00008201"))));
        var token = await tenant.LoginAsync(client);

        MessageStatuses(await RunAndWaitAsync(client, token))[5].Should().Be("IMPORTED");
        mailbox.UidValidity = 2002;
        var rescan = await RunAndWaitAsync(client, token);

        rescan.GetProperty("log").GetProperty("status").GetString().Should().Be("SUCCEEDED");
        MessageStatuses(rescan)[5].Should().Be("DUPLICATE");
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Invoices.IgnoreQueryFilters().CountAsync(i => i.CompanyId == tenant.CompanyId)).Should().Be(1);
        (await db.EmailSyncMessages.Select(m => new { m.CompanyId, m.UidValidity }).Where(m => m.CompanyId == tenant.CompanyId).Select(m => m.UidValidity).Distinct().CountAsync()).Should().Be(2);
    }

    [IntegrationFact]
    public async Task Disconnect_Mid_Run_Should_Fail_The_Run_And_Resume_From_The_Next_Message()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Mail Resume", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var (username, _) = await ConfigureMailboxAsync(tenant, client);
        var mailbox = _factory.Imap.For(username);
        mailbox.Add(1, Mail("r1@vi-du.test", "Hóa đơn 00008301", ("00008301.xml", Xml("00008301"))));
        mailbox.Add(2, Mail("r2@vi-du.test", "Hóa đơn 00008302", ("00008302.xml", Xml("00008302"))));
        mailbox.Add(3, Mail("r3@vi-du.test", "Hóa đơn 00008303", ("00008303.xml", Xml("00008303"))));
        mailbox.DisconnectAfterFetches = 1;
        var token = await tenant.LoginAsync(client);

        var broken = await RunAndWaitAsync(client, token);

        broken.GetProperty("log").GetProperty("status").GetString().Should().Be("FAILED");
        broken.GetProperty("log").GetProperty("errorCode").GetString().Should().Be("EMAIL_IMAP_CONNECT_FAILED");
        MessageStatuses(broken).Keys.Should().BeEquivalentTo(new long[] { 1 });

        mailbox.DisconnectAfterFetches = null;
        var resumed = await RunAndWaitAsync(client, token);

        resumed.GetProperty("log").GetProperty("status").GetString().Should().Be("SUCCEEDED");
        MessageStatuses(resumed).Should().BeEquivalentTo(new Dictionary<long, string> { [2] = "IMPORTED", [3] = "IMPORTED" });
        mailbox.Fetched.Count(uid => uid == 1).Should().Be(1);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Invoices.IgnoreQueryFilters().CountAsync(i => i.CompanyId == tenant.CompanyId)).Should().Be(3);
    }

    [IntegrationFact]
    public async Task Oversized_Message_Should_Be_Skipped_Without_Downloading_It()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Mail Oversize", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var (username, _) = await ConfigureMailboxAsync(tenant, client);
        var mailbox = _factory.Imap.For(username);
        _factory.Services.GetRequiredService<EmailSyncRunOptions>().MaxMessageBytes.Should().Be(2L * 1024 * 1024);
        mailbox.Add(7, Mail("big@vi-du.test", "Thư quá lớn", ("00008401.xml", Xml("00008401"))), declaredSize: 3L * 1024 * 1024);
        var token = await tenant.LoginAsync(client);

        var result = await RunAndWaitAsync(client, token);

        MessageStatuses(result)[7].Should().Be("TOO_LARGE");
        MessageErrorCodes(result)[7].Should().Be("EMAIL_MESSAGE_TOO_LARGE");
        result.GetProperty("log").GetProperty("status").GetString().Should().Be("PARTIAL");
        mailbox.Fetched.Should().BeEmpty();
    }

    [IntegrationFact]
    public async Task Second_Run_While_One_Is_Active_Should_Return_409()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Mail Concurrent", (SellerTaxCode, SellerName));
        using var client = _factory.CreateClient();
        var (username, _) = await ConfigureMailboxAsync(tenant, client);
        var mailbox = _factory.Imap.For(username);
        mailbox.Add(1, Mail("c1@vi-du.test", "Hóa đơn 00008501", ("00008501.xml", Xml("00008501"))));
        var gate = new SemaphoreSlim(0, 1);
        mailbox.FetchGate = gate;
        var token = await tenant.LoginAsync(client);

        var started = await EmailSyncConfigIntegrationTests.SendRawAsync(client, token, HttpMethod.Post, "/api/v1/email-sync/run", null);
        started.StatusCode.Should().Be(HttpStatusCode.Accepted, await started.Content.ReadAsStringAsync());
        var logId = JsonDocument.Parse(await started.Content.ReadAsStringAsync()).RootElement.GetProperty("logId").GetGuid();
        await WaitForStatusAsync(client, token, logId, "RUNNING");

        await EmailSyncConfigIntegrationTests.ExpectProblemAsync(client, token, HttpMethod.Post, "/api/v1/email-sync/run", null, HttpStatusCode.Conflict, "EMAIL_SYNC_ALREADY_RUNNING");

        gate.Release();
        var finished = await WaitForFinishAsync(client, token, logId);
        finished.GetProperty("log").GetProperty("status").GetString().Should().Be("SUCCEEDED");
        var status = await EmailSyncConfigIntegrationTests.SendAsync(client, token, HttpMethod.Get, "/api/v1/email-sync/status");
        status.GetProperty("lastRun").GetProperty("id").GetGuid().Should().Be(logId);
    }

    [IntegrationFact]
    public async Task Auth_Failure_Should_Fail_The_Run_With_A_Translated_Code_And_Pause_Scheduling()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Mail Auth Fail");
        using var client = _factory.CreateClient();
        var (username, _) = await ConfigureMailboxAsync(tenant, client);
        _factory.Imap.For(username).OpenFailure = ImapFailure.AUTHENTICATION_FAILED;
        var token = await tenant.LoginAsync(client);

        var result = await RunAndWaitAsync(client, token);

        result.GetProperty("log").GetProperty("status").GetString().Should().Be("FAILED");
        result.GetProperty("log").GetProperty("errorCode").GetString().Should().Be("EMAIL_IMAP_AUTH_FAILED");
        var status = await EmailSyncConfigIntegrationTests.SendAsync(client, token, HttpMethod.Get, "/api/v1/email-sync/status");
        status.GetProperty("blockedReason").GetString().Should().Be("PAUSED_AFTER_AUTH_FAILURE");
    }

    [IntegrationFact]
    public async Task Sync_Endpoints_Should_Enforce_Roles_And_Report_Missing_Configuration()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Mail Roles");
        using var client = _factory.CreateClient();
        var accountant = await tenant.LoginAsync(client);
        var (_, ownerEmail) = await tenant.AddUserAsync(UserRole.OWNER);
        var owner = await UploadTestTenant.LoginAsync(client, ownerEmail);

        await EmailSyncConfigIntegrationTests.ExpectProblemAsync(client, accountant, HttpMethod.Post, "/api/v1/email-sync/run", null, HttpStatusCode.NotFound, "EMAIL_SYNC_NOT_CONFIGURED");
        var status = await EmailSyncConfigIntegrationTests.SendAsync(client, accountant, HttpMethod.Get, "/api/v1/email-sync/status");
        status.GetProperty("configured").GetBoolean().Should().BeFalse();

        foreach (var (method, path) in new[] { (HttpMethod.Post, "/api/v1/email-sync/run"), (HttpMethod.Get, "/api/v1/email-sync/logs"), (HttpMethod.Get, "/api/v1/email-sync/status"), (HttpMethod.Get, $"/api/v1/email-sync/logs/{Guid.NewGuid()}") })
        {
            var response = await EmailSyncConfigIntegrationTests.SendRawAsync(client, owner, method, path, null);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, path);
        }

        await EmailSyncConfigIntegrationTests.ExpectProblemAsync(client, accountant, HttpMethod.Get, $"/api/v1/email-sync/logs/{Guid.NewGuid()}", null, HttpStatusCode.NotFound, "EMAIL_SYNC_LOG_NOT_FOUND");
    }

    [IntegrationFact]
    public async Task System_Account_Should_Be_Unable_To_Log_In_And_Hidden_From_User_Admin()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Mail System User");
        using var client = _factory.CreateClient();
        await ConfigureMailboxAsync(tenant, client);
        var token = await tenant.LoginAsync(client);
        await RunAndWaitAsync(client, token);

        Guid systemId;
        string systemEmail;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var system = await db.Users.SingleAsync(u => u.CompanyId == tenant.CompanyId && u.IsSystemAccount);
            systemId = system.Id;
            systemEmail = system.Email;
            system.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(UploadTestTenant.Password);
            system.IsActive = true;
            await db.SaveChangesAsync();
        }

        systemEmail.Should().EndWith("@system.invalid");
        var login = await client.PostAsync("/api/v1/auth/login", new StringContent(
            JsonSerializer.Serialize(new { email = systemEmail, password = UploadTestTenant.Password }), Encoding.UTF8, "application/json"));
        login.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var (_, adminEmail) = await tenant.AddUserAsync(UserRole.ADMIN);
        var admin = await UploadTestTenant.LoginAsync(client, adminEmail);
        var users = await EmailSyncConfigIntegrationTests.SendAsync(client, admin, HttpMethod.Get, "/api/v1/admin/users");
        users.ToString().Should().NotContain(systemId.ToString()).And.NotContain("@system.invalid");
        (await EmailSyncConfigIntegrationTests.SendRawAsync(client, admin, HttpMethod.Delete, $"/api/v1/admin/users/{systemId}", new { reason = "Thử xóa tài khoản hệ thống" })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await RunAndWaitAsync(client, token);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var system = await db.Users.SingleAsync(u => u.Id == systemId);
            system.IsActive.Should().BeFalse();
            system.PasswordHash.Should().Be(EmailSyncSystemAccount.LockedPasswordHash);
        }
    }

    [IntegrationFact]
    public async Task Stale_Running_Log_Should_Be_Marked_Interrupted_And_Not_Block_A_New_Run()
    {
        await using var tenant = await UploadTestTenant.CreateAsync(_factory, "Mail Stale");
        using var client = _factory.CreateClient();
        await ConfigureMailboxAsync(tenant, client);
        Guid staleId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var config = await db.EmailSyncConfigs.SingleAsync(c => c.CompanyId == tenant.CompanyId);
            var stale = new EmailSyncLog
            {
                CompanyId = tenant.CompanyId,
                ConfigId = config.Id,
                Trigger = EmailSyncTrigger.SCHEDULED,
                Status = EmailSyncRunStatus.RUNNING,
                StartedAt = DateTimeOffset.UtcNow.AddHours(-1)
            };
            db.EmailSyncLogs.Add(stale);
            await db.SaveChangesAsync();
            staleId = stale.Id;

            var duplicate = new EmailSyncLog
            {
                CompanyId = tenant.CompanyId,
                ConfigId = config.Id,
                Trigger = EmailSyncTrigger.MANUAL,
                Status = EmailSyncRunStatus.QUEUED,
                StartedAt = DateTimeOffset.UtcNow
            };
            db.EmailSyncLogs.Add(duplicate);
            var act = () => db.SaveChangesAsync();
            await act.Should().ThrowAsync<DbUpdateException>();
        }

        var token = await tenant.LoginAsync(client);
        var result = await RunAndWaitAsync(client, token);

        result.GetProperty("log").GetProperty("status").GetString().Should().Be("SUCCEEDED");
        var stalled = await EmailSyncConfigIntegrationTests.SendAsync(client, token, HttpMethod.Get, $"/api/v1/email-sync/logs/{staleId}");
        stalled.GetProperty("log").GetProperty("status").GetString().Should().Be("INTERRUPTED");
        stalled.GetProperty("log").GetProperty("errorCode").GetString().Should().Be("EMAIL_SYNC_INTERRUPTED");
        var logs = await EmailSyncConfigIntegrationTests.SendAsync(client, token, HttpMethod.Get, "/api/v1/email-sync/logs?page=1&pageSize=10");
        logs.GetProperty("totalCount").GetInt32().Should().Be(2);
    }

    private async Task<(string Username, string Password)> ConfigureMailboxAsync(UploadTestTenant tenant, HttpClient client)
    {
        var (_, adminEmail) = await tenant.AddUserAsync(UserRole.ADMIN);
        var admin = await UploadTestTenant.LoginAsync(client, adminEmail);
        var username = $"hoadon-{Guid.NewGuid():N}@vi-du.test";
        var password = "MatKhauDongBo-" + Guid.NewGuid().ToString("N");
        var body = new { host = "imap.vi-du.test", port = 993, username, password, folder = "INBOX", syncFromDate = "2026-12-01", intervalMinutes = 30, isEnabled = true };
        (await EmailSyncConfigIntegrationTests.SendRawAsync(client, admin, HttpMethod.Put, AdminEndpoint, body)).StatusCode.Should().Be(HttpStatusCode.OK);
        return (username, password);
    }

    private static async Task<JsonElement> RunAndWaitAsync(HttpClient client, string token)
    {
        var started = await EmailSyncConfigIntegrationTests.SendRawAsync(client, token, HttpMethod.Post, "/api/v1/email-sync/run", null);
        var text = await started.Content.ReadAsStringAsync();
        started.StatusCode.Should().Be(HttpStatusCode.Accepted, text);
        var logId = JsonDocument.Parse(text).RootElement.GetProperty("logId").GetGuid();
        return await WaitForFinishAsync(client, token, logId);
    }

    private static async Task<JsonElement> WaitForFinishAsync(HttpClient client, string token, Guid logId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var detail = await EmailSyncConfigIntegrationTests.SendAsync(client, token, HttpMethod.Get, $"/api/v1/email-sync/logs/{logId}");
            var status = detail.GetProperty("log").GetProperty("status").GetString();
            if (status is not ("QUEUED" or "RUNNING"))
            {
                return detail;
            }

            DateTime.UtcNow.Should().BeBefore(deadline, "the sync run should finish");
            await Task.Delay(100);
        }
    }

    private static async Task WaitForStatusAsync(HttpClient client, string token, Guid logId, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var detail = await EmailSyncConfigIntegrationTests.SendAsync(client, token, HttpMethod.Get, $"/api/v1/email-sync/logs/{logId}");
            if (detail.GetProperty("log").GetProperty("status").GetString() == expected)
            {
                return;
            }

            DateTime.UtcNow.Should().BeBefore(deadline);
            await Task.Delay(50);
        }
    }

    private async Task AssertPasswordNeverLeakedAsync(Guid companyId, string password)
    {
        _factory.Imap.PasswordsSeen.Should().Contain(password);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var payloads = (await db.AuditLogs.Where(a => a.CompanyId == companyId).Select(a => a.PayloadJson).ToListAsync())
            .Select(p => p ?? string.Empty)
            .ToList();
        payloads.Should().NotBeEmpty();
        payloads.Should().NotContain(p => p.Contains(password));
        payloads.Should().Contain(p => p.Contains("EMAIL_SYNC"));
        var rows = (await db.EmailSyncMessages.Where(m => m.CompanyId == companyId).Select(m => m.ResultJson).ToListAsync())
            .Select(r => r ?? string.Empty)
            .ToList();
        rows.Should().NotContain(r => r.Contains(password));
        _factory.Logs.Messages.Should().NotContain(m => m.Contains(password));
    }

    private static Dictionary<long, string> MessageStatuses(JsonElement detail) =>
        detail.GetProperty("messages").EnumerateArray()
            .ToDictionary(m => m.GetProperty("uid").GetInt64(), m => m.GetProperty("status").GetString()!);

    private static Dictionary<long, string?> MessageErrorCodes(JsonElement detail) =>
        detail.GetProperty("messages").EnumerateArray()
            .ToDictionary(m => m.GetProperty("uid").GetInt64(), m => m.GetProperty("errorCode").GetString());

    private static MimeMessage Mail(string messageId, string subject, params (string Name, byte[] Data)[] attachments)
    {
        var message = new MimeMessage
        {
            MessageId = messageId,
            Subject = subject,
            Date = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.FromHours(7))
        };
        message.From.Add(new MailboxAddress("Kế toán nhà cung cấp", "ke-toan@nha-cung-cap.test"));
        message.To.Add(new MailboxAddress("Hộp thư hóa đơn", "hoadon@vi-du.test"));
        var builder = new BodyBuilder { TextBody = "Kính gửi Quý khách hóa đơn điện tử." };
        foreach (var (name, data) in attachments)
        {
            builder.Attachments.Add(name, data);
        }

        message.Body = builder.ToMessageBody();
        return message;
    }

    private static byte[] Xml(string invoiceNumber) =>
        SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: SellerTaxCode,
            certCommonName: SellerName,
            serialCode: "C26MTD",
            invoiceNumber: invoiceNumber,
            issuer: TestPki.SharedRoot,
            dlhdonId: $"MAIL{invoiceNumber}",
            buyerTaxCode: BuyerTaxCode).XmlBytes;

    private static byte[] Pdf(string invoiceNumber) =>
        InvoicePdfFactory.CreateTextPdf(new[]
        {
            SellerName,
            $"Mã số thuế: {SellerTaxCode}",
            "Ngày 25 tháng 11 năm 2026",
            "Ký hiệu: 2C26MTD",
            $"Số: {invoiceNumber}",
            "Cộng tiền bán hàng hóa, dịch vụ: 300.000",
            $"Mã tra cứu: MAIL{invoiceNumber}"
        });
}
