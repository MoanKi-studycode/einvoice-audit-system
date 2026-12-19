using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Persistence;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;

namespace EInvoiceAudit.IntegrationTests;

public class EvidencePackIntegrationTests : IClassFixture<EvidencePackIntegrationTests.Factory>
{
    private const string SellerTaxCode = "0107777777";
    private const string SellerName = "CÔNG TY TNHH CHỨNG CỨ GIẢ LẬP";
    private const string DownloadAction = "DOWNLOAD";
    private const string ReportPath = "bien-ban-hau-kiem.pdf";
    private const string ManifestPath = "manifest.json";

    private readonly Factory _factory;

    public EvidencePackIntegrationTests(Factory factory)
    {
        _factory = factory;
    }

    [IntegrationTheory]
    [InlineData(UserRole.ACCOUNTANT)]
    [InlineData(UserRole.ADMIN)]
    public async Task Pack_Should_Contain_Original_Bytes_And_A_Manifest_That_Matches_Every_File(UserRole role)
    {
        await using var tenant = await CreateTenantAsync("Evidence Full");
        var (xml, pdf) = InvoiceFiles("00000501");
        using var client = _factory.CreateClient();
        var invoiceId = await UploadAsync(tenant, client, ("1C26TEV_00000501.xml", xml), ("1C26TEV_00000501.pdf", pdf));
        var (userId, email) = await tenant.AddUserAsync(role);
        var checksBefore = await CountChecksAsync(invoiceId);
        var statusBefore = (await tenant.LoadInvoiceAsync(invoiceId)).AuditStatus;
        var archiveBefore = _factory.ArchiveState();

        using var response = await GetPackAsync(client, await UploadTestTenant.LoginAsync(client, email), invoiceId);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/zip");
        response.Content.Headers.ContentDisposition!.FileName.Should().Contain("00000501").And.EndWith(".zip");
        var files = await ReadZipAsync(response);
        files.Keys.Should().Contain(new[] { ReportPath, ManifestPath, "original/1C26TEV_00000501.xml", "original/1C26TEV_00000501.pdf" });
        files["original/1C26TEV_00000501.xml"].Should().Equal(xml);
        files["original/1C26TEV_00000501.pdf"].Should().Equal(pdf);

        var manifest = AssertManifestMatches(files);
        manifest.GetProperty("formatVersion").GetString().Should().Be("1.0");
        manifest.GetProperty("timestamp").ValueKind.Should().Be(JsonValueKind.Null);
        manifest.GetProperty("audit").GetProperty("runNos").EnumerateArray().Select(r => r.GetInt32()).Should().Equal(1, 2);
        var report = ReadPdfText(files[ReportPath]);
        foreach (var layer in new[] { "Chữ ký số người bán", "Thời điểm ký số", "Hiệu lực chứng thư số", "Công thức và thuế GTGT", "Tra cứu MST người bán", "Đối chiếu PDF với XML" })
        {
            report.Should().Contain(layer);
        }

        manifest.GetProperty("audit").GetProperty("status").GetString().Should().Be(statusBefore.ToString());

        var tampered = files.ToDictionary(f => f.Key, f => f.Value.ToArray());
        tampered["original/1C26TEV_00000501.xml"][100] ^= 1;
        FindMismatches(tampered).Should().Equal("original/1C26TEV_00000501.xml");

        (await CountChecksAsync(invoiceId)).Should().Be(checksBefore);
        (await tenant.LoadInvoiceAsync(invoiceId)).AuditStatus.Should().Be(statusBefore);
        _factory.ArchiveState().Should().Equal(archiveBefore);

        var log = await LoadDownloadLogAsync(tenant, userId);
        log.EntityType.Should().Be("InvoiceEvidencePack");
        log.EntityId.Should().Be(invoiceId.ToString());
        log.PayloadJson.Should().Contain(Sha256(files[ManifestPath]));
        log.PayloadJson.Should().NotContain(SellerTaxCode).And.NotContain(SellerName);
    }

    [IntegrationFact]
    public async Task Report_Should_Be_Readable_Vietnamese_And_State_Its_Limits()
    {
        await using var tenant = await CreateTenantAsync("Evidence Report");
        var (xml, _) = InvoiceFiles("00000502");
        using var client = _factory.CreateClient();
        var invoiceId = await UploadAsync(tenant, client, ("1C26TEV_00000502.xml", xml));

        using var response = await GetPackAsync(client, await tenant.LoginAsync(client), invoiceId);

        var files = await ReadZipAsync(response);
        var text = ReadPdfText(files[ReportPath]);
        text.Should().Contain("BIÊN BẢN KẾT QUẢ HẬU KIỂM");
        text.Should().Contain(SellerName).And.Contain("00000502");
        text.Should().Contain("Chữ ký số người bán").And.Contain("Hiệu lực chứng thư số");
        text.Should().Contain("không phải văn bản công chứng, chứng thực");
        text.Replace(" ", string.Empty).Should().Contain(Sha256(xml));
        var manifest = AssertManifestMatches(files);
        MissingCodes(manifest).Should().Contain("PDF_NOT_AVAILABLE");
    }

    [IntegrationFact]
    public async Task Archived_Crl_Without_A_Recorded_Hash_Should_Not_Be_Called_Used()
    {
        await using var tenant = await CreateTenantAsync("Evidence Old");
        var crl = _factory.SeedRootCrl();
        var (xml, _) = InvoiceFiles("00000503");
        using var client = _factory.CreateClient();
        var invoiceId = await UploadAsync(tenant, client, ("1C26TEV_00000503.xml", xml));

        using var response = await GetPackAsync(client, await tenant.LoginAsync(client), invoiceId);

        var manifest = AssertManifestMatches(await ReadZipAsync(response));
        var entry = CrlEntries(manifest).Single(e => e.GetProperty("sha256").GetString() == Sha256(crl));
        entry.GetProperty("usage").GetString().Should().Be("ARCHIVED_SAME_ISSUER");
        CrlEntries(manifest).Should().OnlyContain(e => e.GetProperty("usage").GetString() == "ARCHIVED_SAME_ISSUER");
        MissingCodes(manifest).Should().Contain("CRL_USAGE_NOT_RECORDED");
    }

    [IntegrationFact]
    public async Task New_Audit_Should_Record_The_Crl_It_Used_And_The_Pack_Should_Include_It()
    {
        using var online = new OnlineFactory();
        await using var tenant = await UploadTestTenant.CreateAsync(online, "Evidence New", (SellerTaxCode, SellerName));
        var (xml, _) = InvoiceFiles("00000504", online.Intermediate);
        using var client = online.CreateClient();
        var invoiceId = await UploadAsync(tenant, client, ("1C26TEV_00000504.xml", xml));

        var details = UploadTestTenant.ReadDetails(await tenant.LoadLatestCheckAsync(invoiceId, AuditCheckCode.CA_CHAIN));
        details.Should().ContainKey("crlSha256");
        details["crlSha256"].Should().Be(Sha256(online.RootCrl));

        using var response = await GetPackAsync(client, await tenant.LoginAsync(client), invoiceId);

        var files = await ReadZipAsync(response);
        var manifest = AssertManifestMatches(files);
        var entry = CrlEntries(manifest).Should().ContainSingle().Subject;
        entry.GetProperty("usage").GetString().Should().Be("USED_IN_AUDIT");
        files[entry.GetProperty("path").GetString()!].Should().Equal(online.RootCrl);
        MissingCodes(manifest).Should().NotContain("CRL_USAGE_NOT_RECORDED").And.NotContain("CRL_USED_NOT_ARCHIVED")
            .And.Contain("SIGNER_REVOCATION_DATA_NOT_STORED");
    }

    [IntegrationFact]
    public async Task Recorded_Crl_That_Is_Not_In_The_Archive_Should_Be_Listed_As_Missing()
    {
        await using var tenant = await CreateTenantAsync("Evidence Lost Crl");
        var (xml, _) = InvoiceFiles("00000505");
        using var client = _factory.CreateClient();
        var invoiceId = await UploadAsync(tenant, client, ("1C26TEV_00000505.xml", xml));
        var lost = new string('a', 64);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var check = await db.AuditChecks.SingleAsync(c => c.InvoiceId == invoiceId && c.CheckCode == AuditCheckCode.CA_CHAIN);
            check.DetailsJson = JsonSerializer.Serialize(new Dictionary<string, string> { ["crlSha256"] = lost });
            await db.SaveChangesAsync();
        }

        using var response = await GetPackAsync(client, await tenant.LoginAsync(client), invoiceId);

        var manifest = AssertManifestMatches(await ReadZipAsync(response));
        var missing = manifest.GetProperty("missing").EnumerateArray()
            .Single(m => m.GetProperty("code").GetString() == "CRL_USED_NOT_ARCHIVED");
        missing.GetProperty("description").GetString().Should().Contain(lost);
    }

    [IntegrationTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Owner_Should_Get_403_And_No_Download_Log(bool maskingEnabled)
    {
        await using var tenant = await CreateTenantAsync("Evidence Owner");
        await tenant.SetMaskSensitiveFieldsForOwnerAsync(maskingEnabled);
        using var client = _factory.CreateClient();
        var invoiceId = await UploadAsync(tenant, client, ("1C26TEV_00000506.xml", InvoiceFiles("00000506").Xml));
        var (ownerId, email) = await tenant.AddUserAsync(UserRole.OWNER);

        using var response = await GetPackAsync(client, await UploadTestTenant.LoginAsync(client, email), invoiceId);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "FORBIDDEN");
        (await tenant.CountAuditLogsAsync(ownerId, DownloadAction)).Should().Be(0);

        using var anonymous = await client.GetAsync(PackUrl(invoiceId));
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [IntegrationFact]
    public async Task Other_Company_And_Deleted_Invoices_Should_Return_404()
    {
        await using var tenant = await CreateTenantAsync("Evidence Scope");
        await using var other = await CreateTenantAsync("Evidence Scope Other");
        using var client = _factory.CreateClient();
        var token = await tenant.LoginAsync(client);
        var invoiceId = await UploadAsync(tenant, client, ("1C26TEV_00000507.xml", InvoiceFiles("00000507").Xml));

        using var foreign = await GetPackAsync(client, await other.LoginAsync(client), invoiceId);
        await AssertProblemAsync(foreign, HttpStatusCode.NotFound, "INVOICE_NOT_FOUND");

        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/invoices/{invoiceId}")
        {
            Content = JsonContent.Create(new SoftDeleteInvoiceRequest("Kiểm thử xóa mềm"))
        };
        delete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await client.SendAsync(delete)).StatusCode.Should().Be(HttpStatusCode.OK);

        using var deleted = await GetPackAsync(client, token, invoiceId);
        await AssertProblemAsync(deleted, HttpStatusCode.NotFound, "INVOICE_NOT_FOUND");
        (await tenant.CountAuditLogsAsync(tenant.UserId, DownloadAction)).Should().Be(0);
    }

    [IntegrationFact]
    public async Task Stored_File_That_No_Longer_Matches_Its_Hash_Should_Block_The_Pack()
    {
        await using var tenant = await CreateTenantAsync("Evidence Tampered");
        using var client = _factory.CreateClient();
        var invoiceId = await UploadAsync(tenant, client, ("1C26TEV_00000508.xml", InvoiceFiles("00000508").Xml));
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
            using var changed = new MemoryStream(InvoiceFiles("00000599").Xml);
            var stored = await storage.UploadAsync(tenant.CompanyId, "xml", "application/xml", changed);
            var file = await db.InvoiceFiles.SingleAsync(f => f.InvoiceId == invoiceId);
            file.ObjectKey = stored.ObjectKey;
            await db.SaveChangesAsync();
        }

        using var response = await GetPackAsync(client, await tenant.LoginAsync(client), invoiceId);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "STORED_FILE_HASH_MISMATCH");
        (await tenant.CountAuditLogsAsync(tenant.UserId, DownloadAction)).Should().Be(0);
    }

    [IntegrationFact]
    public async Task Invoice_Without_Xml_Should_Return_A_Business_Error()
    {
        await using var tenant = await CreateTenantAsync("Evidence Pdf Only");
        using var client = _factory.CreateClient();
        var invoiceId = await UploadAsync(tenant, client, ("1C26TEV_00000509.pdf", InvoiceFiles("00000509").Pdf));

        using var response = await GetPackAsync(client, await tenant.LoginAsync(client), invoiceId);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "EVIDENCE_PACK_XML_REQUIRED");
    }

    [IntegrationFact]
    public async Task Dangerous_Original_Filename_Should_Stay_Inside_The_Pack_Folder()
    {
        await using var tenant = await CreateTenantAsync("Evidence Zip Slip");
        using var client = _factory.CreateClient();
        var invoiceId = await UploadAsync(tenant, client, ("1C26TEV_00000510.xml", InvoiceFiles("00000510").Xml));
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.InvoiceFiles.SingleAsync(f => f.InvoiceId == invoiceId)).OriginalFilename = @"..\..\etc/..";
            await db.SaveChangesAsync();
        }

        using var response = await GetPackAsync(client, await tenant.LoginAsync(client), invoiceId);

        var files = await ReadZipAsync(response);
        files.Keys.Should().OnlyContain(path => !path.Split('/', StringSplitOptions.None).Contains("..") && !path.Contains('\\') && !path.StartsWith('/'));
        AssertManifestMatches(files);
    }

    private Task<UploadTestTenant> CreateTenantAsync(string label) =>
        UploadTestTenant.CreateAsync(_factory, label, (SellerTaxCode, SellerName));

    private static string PackUrl(Guid invoiceId) => $"/api/v1/invoices/{invoiceId}/evidence-pack";

    private static async Task<HttpResponseMessage> GetPackAsync(HttpClient client, string token, Guid invoiceId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, PackUrl(invoiceId));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<Guid> UploadAsync(UploadTestTenant tenant, HttpClient client, params (string Name, byte[] Content)[] files)
    {
        using var multipart = new MultipartFormDataContent { { new StringContent("INPUT"), "direction" } };
        foreach (var (name, content) in files)
        {
            multipart.Add(new ByteArrayContent(content), "files", name);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/invoices/upload") { Content = multipart };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tenant.LoginAsync(client));
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var batch = await response.Content.ReadFromJsonAsync<BatchUploadResponse>();
        return batch!.Processed.Select(p => p.InvoiceId).Distinct().Should().ContainSingle(body).Subject;
    }

    private static (byte[] Xml, byte[] Pdf) InvoiceFiles(string number, X509Certificate2? issuer = null)
    {
        var xml = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: SellerTaxCode,
            sellerName: SellerName,
            certTaxCode: SellerTaxCode,
            certCommonName: SellerName,
            templateCode: "1",
            serialCode: "C26TEV",
            invoiceNumber: number,
            mccqt: null,
            issuer: issuer ?? TestPki.SharedRoot,
            dlhdonId: $"EVD{number}",
            buyerTaxCode: "0105555555",
            buyerName: "Công ty Người Mua Giả Lập").XmlBytes;
        var pdf = InvoicePdfFactory.CreateTextPdf(new[]
        {
            SellerName,
            $"Mã số thuế: {SellerTaxCode}",
            "Ký hiệu: 1C26TEV",
            $"Số: {number}",
            "Tổng cộng tiền thanh toán: 300.000"
        });
        return (xml, pdf);
    }

    private static async Task<Dictionary<string, byte[]>> ReadZipAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var archive = new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            files.Add(entry.FullName, buffer.ToArray());
        }

        return files;
    }

    private static JsonElement AssertManifestMatches(IReadOnlyDictionary<string, byte[]> files)
    {
        var manifest = ParseManifest(files);
        var paths = manifest.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("path").GetString()).ToList();
        paths.Should().BeEquivalentTo(files.Keys.Where(k => k != ManifestPath));
        FindMismatches(files).Should().BeEmpty();
        return manifest;
    }

    private static List<string> FindMismatches(IReadOnlyDictionary<string, byte[]> files) =>
        ParseManifest(files).GetProperty("files").EnumerateArray()
            .Where(f =>
            {
                var content = files[f.GetProperty("path").GetString()!];
                return f.GetProperty("sha256").GetString() != Sha256(content) || f.GetProperty("sizeBytes").GetInt64() != content.Length;
            })
            .Select(f => f.GetProperty("path").GetString()!)
            .ToList();

    private static JsonElement ParseManifest(IReadOnlyDictionary<string, byte[]> files)
    {
        using var document = JsonDocument.Parse(files[ManifestPath]);
        return document.RootElement.Clone();
    }

    private static List<JsonElement> CrlEntries(JsonElement manifest) =>
        manifest.GetProperty("files").EnumerateArray().Where(f => f.GetProperty("kind").GetString() == "CRL").ToList();

    private static List<string?> MissingCodes(JsonElement manifest) =>
        manifest.GetProperty("missing").EnumerateArray().Select(m => m.GetProperty("code").GetString()).ToList();

    private static string ReadPdfText(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return string.Join(' ', document.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
    }

    private static string Sha256(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string errorCode)
    {
        response.StatusCode.Should().Be(status);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().Should().Be(errorCode);
    }

    private async Task<int> CountChecksAsync(Guid invoiceId)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditChecks
            .IgnoreQueryFilters().CountAsync(c => c.InvoiceId == invoiceId);
    }

    private async Task<AuditLog> LoadDownloadLogAsync(UploadTestTenant tenant, Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditLogs.AsNoTracking()
            .SingleAsync(a => a.CompanyId == tenant.CompanyId && a.UserId == userId && a.Action == DownloadAction);
    }

    public class Factory : ApiWebApplicationFactory
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "einvoice-it-crl-" + Guid.NewGuid().ToString("N"));

        protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration() => new Dictionary<string, string?>
        {
            ["CA_CRL_PINNED_PATH"] = string.Empty,
            ["CA_CRL_ARCHIVE_PATH"] = _directory
        };

        public byte[] SeedRootCrl()
        {
            var crl = BuildCrl(TestPki.SharedRoot, 41);
            Services.GetRequiredService<ICrlArchive>().Store(TestPki.SharedRoot.SubjectName, 41, crl);
            return crl;
        }

        public IReadOnlyList<string> ArchiveState() => Directory.Exists(_directory)
            ? Directory.GetFiles(_directory).Order().Select(f => $"{Path.GetFileName(f)}:{Sha256(File.ReadAllBytes(f))}").ToList()
            : Array.Empty<string>();

        protected static byte[] BuildCrl(X509Certificate2 issuer, BigInteger number) =>
            new CertificateRevocationListBuilder().Build(
                issuer, number, DateTimeOffset.UtcNow.AddDays(30), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, DateTimeOffset.UtcNow.AddDays(-1));

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
    }

    private sealed class OnlineFactory : Factory, IRevocationDataSource, ITrustedCaStore
    {
        private const string CrlUrl = "http://127.0.0.1:1/root.crl";

        public OnlineFactory()
        {
            Intermediate = TestPki.IssueIntermediate(TestPki.SharedRoot, $"CN=Evidence Issuing CA {Guid.NewGuid():N}, C=VN", CrlUrl);
            RootCrl = BuildCrl(TestPki.SharedRoot, 42);
        }

        public X509Certificate2 Intermediate { get; }
        public byte[] RootCrl { get; }
        public string SourcePath => "in-memory";

        public IReadOnlyList<X509Certificate2> GetRoots() => new[] { TestPki.PublicOnly(TestPki.SharedRoot) };

        public IReadOnlyList<X509Certificate2> GetIntermediates() => new[] { TestPki.PublicOnly(Intermediate) };

        public byte[]? GetCrl(Uri uri, TimeSpan timeout) => uri.AbsoluteUri == CrlUrl ? RootCrl : null;

        public byte[]? PostOcsp(Uri uri, byte[] request, TimeSpan timeout) => null;

        protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration() =>
            new Dictionary<string, string?>(base.AdditionalConfiguration()) { ["CA_REVOCATION_MODE"] = "Online" };

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IRevocationDataSource>(this);
                services.AddSingleton<ITrustedCaStore>(this);
            });
        }
    }
}
