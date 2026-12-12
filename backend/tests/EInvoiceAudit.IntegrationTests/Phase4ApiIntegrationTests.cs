using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.Excel;
using EInvoiceAudit.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class Phase4ApiIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private readonly ApiWebApplicationFactory _factory;

    public Phase4ApiIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task Upload_Pairing_Idempotency_ManualKey_Download_ExportZip_And_SoftDelete_Should_Work_EndToEnd()
    {
        using var client = _factory.CreateClient();

        Guid testCompanyId = Guid.Empty;
        Guid testUserId = Guid.Empty;
        var testEmail = $"upload-e2e-{Guid.NewGuid():N}@local.test";
        var sampleXml913 = ReadSampleFile("2C26MYY_00000913.xml");
        var samplePdf913 = ReadSampleFile("2C26MYY_00000913.pdf");
        var sampleXml914 = ReadSampleFile("2C26MYY_00000914.xml");
        var samplePdf914 = ReadSampleFile("2C26MYY_00000914.pdf");

        var createdInvoiceIds = new List<Guid>();
        var createdCacheTaxCodes = new List<string>();

        try
        {
            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var hasher = scope.ServiceProvider.GetRequiredService<Application.Common.Interfaces.IPasswordHasher>();

                var company = new Company
                {
                    Id = Guid.NewGuid(),
                    Name = "Isolated Upload Test Company",
                    TaxCode = "056169000243",
                    LegacyTaxCode = "4201400541"
                };
                var user = new User
                {
                    Id = Guid.NewGuid(),
                    CompanyId = company.Id,
                    Email = testEmail,
                    PasswordHash = hasher.Hash("TestPass@123"),
                    FullName = "Upload Test Admin",
                    Role = UserRole.ADMIN,
                    IsActive = true
                };
                db.Companies.Add(company);
                db.Users.Add(user);
                await db.SaveChangesAsync();
                testCompanyId = company.Id;
                testUserId = user.Id;
            }

            var adminToken = await LoginAndGetAccessTokenAsync(client, testEmail, "TestPass@123");

            await SeedPartnerTaxCacheAsync("056169000243", "HỘ KINH DOANH LẠI THỊ NGỌC LAN");
            createdCacheTaxCodes.Add("056169000243");

            var pdfOnlyResp = await PostMultipartUploadAsync(
                client,
                adminToken,
                "OUTPUT",
                ("2C26MYY_00000913.pdf", samplePdf913, "application/pdf"));

            pdfOnlyResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var pdfOnlyResult = await pdfOnlyResp.Content.ReadFromJsonAsync<BatchUploadResponse>();
            pdfOnlyResult!.TotalFilesReceived.Should().Be(1);
            pdfOnlyResult.Processed.Should().HaveCount(1);
            pdfOnlyResult.Processed[0].Outcome.Should().Be("CREATED_PENDING_XML");
            pdfOnlyResult.Processed[0].AuditStatus.Should().Be("PENDING_XML");
            var invoice913Id = pdfOnlyResult.Processed[0].InvoiceId;
            createdInvoiceIds.Add(invoice913Id);

            var dupPdfResp = await PostMultipartUploadAsync(
                client,
                adminToken,
                "OUTPUT",
                ("2C26MYY_00000913.pdf", samplePdf913, "application/pdf"));

            dupPdfResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var dupPdfResult = await dupPdfResp.Content.ReadFromJsonAsync<BatchUploadResponse>();
            dupPdfResult!.Processed.Should().BeEmpty();
            dupPdfResult.SkippedDuplicates.Should().HaveCount(1);
            dupPdfResult.SkippedDuplicates[0].Outcome.Should().Be("DUPLICATE_FILE_SKIPPED");
            dupPdfResult.SkippedDuplicates[0].InvoiceId.Should().Be(invoice913Id);

            var xmlPairResp = await PostMultipartUploadAsync(
                client,
                adminToken,
                "OUTPUT",
                ("2C26MYY_00000913.xml", sampleXml913, "application/xml"));

            xmlPairResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var xmlPairResult = await xmlPairResp.Content.ReadFromJsonAsync<BatchUploadResponse>();
            xmlPairResult!.Processed.Should().HaveCount(1);
            xmlPairResult.Processed[0].InvoiceId.Should().Be(invoice913Id);
            xmlPairResult.Processed[0].AuditStatus.Should().NotBe("PENDING_XML").And.NotBe("INVALID");

            var detailResp = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/invoices/{invoice913Id}", adminToken);
            detailResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var detail = await detailResp.Content.ReadFromJsonAsync<InvoiceDetailDto>();
            detail!.InvoiceNumber.Should().Be("00000913");
            detail.Files.Should().HaveCount(2);
            detail.Files.Select(f => f.FileType).Should().BeEquivalentTo(new[] { "PDF", "XML" });
            detail.Items.Should().NotBeEmpty();
            detail.AuditChecks.Should().Contain(c => c.CheckCode == "SIGNATURE" && c.Status == "PASS");
            detail.AuditChecks.Should().Contain(c => c.CheckCode == "PDF_CROSSCHECK" && c.Status == "PASS");

            byte[] batchZipBytes;
            using (var ms = new MemoryStream())
            {
                using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    await WriteZipEntryAsync(archive, "2C26MYY_00000914.pdf", samplePdf914);
                    await WriteZipEntryAsync(archive, "2C26MYY_00000914.xml", sampleXml914);
                    await WriteZipEntryAsync(archive, "logo.png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
                }

                batchZipBytes = ms.ToArray();
            }

            var zipUploadResp = await PostMultipartUploadAsync(
                client,
                adminToken,
                "OUTPUT",
                ("batch_914.zip", batchZipBytes, "application/zip"));

            zipUploadResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var zipUploadResult = await zipUploadResp.Content.ReadFromJsonAsync<BatchUploadResponse>();
            zipUploadResult!.Processed.Should().HaveCount(2);
            zipUploadResult.Processed.Select(p => p.InvoiceId).Distinct().Should().HaveCount(1);
            zipUploadResult.Rejected.Should().Contain(r => r.Filename == "logo.png");
            var invoice914Id = zipUploadResult.Processed[0].InvoiceId;
            createdInvoiceIds.Add(invoice914Id);

            var blankPdfBytes = CreateBlankScannedPdf();
            var scannedResp = await PostMultipartUploadAsync(
                client,
                adminToken,
                "INPUT",
                ("scanned_receipt.pdf", blankPdfBytes, "application/pdf"));

            scannedResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var scannedResult = await scannedResp.Content.ReadFromJsonAsync<BatchUploadResponse>();
            scannedResult!.Processed.Should().HaveCount(1);
            scannedResult.Processed[0].AuditStatus.Should().Be("MANUAL_REVIEW");
            var scannedInvoiceId = scannedResult.Processed[0].InvoiceId;
            createdInvoiceIds.Add(scannedInvoiceId);

            var manualKeyReq = new ManualKeyRequest(
                SellerTaxCode: "0312345678",
                TemplateCode: "1",
                SerialCode: "C26TST",
                InvoiceNumber: $"M{Random.Shared.Next(100000, 999999)}",
                IssueDate: new DateOnly(2026, 11, 20),
                TotalAmount: 250000m,
                SellerName: "Manual Test Vendor");

            var manualKeyResp = await SendJsonWithBearerAsync(
                client,
                HttpMethod.Patch,
                $"/api/v1/invoices/{scannedInvoiceId}/manual-key",
                adminToken,
                manualKeyReq);

            manualKeyResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var updatedManual = await manualKeyResp.Content.ReadFromJsonAsync<InvoiceDetailDto>();
            updatedManual!.AuditStatus.Should().Be("PENDING_XML");
            updatedManual.SellerTaxCode.Should().Be("0312345678");
            updatedManual.TotalAmount.Should().Be(250000m);

            byte[] zipSlipBytes;
            using (var ms = new MemoryStream())
            {
                using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    await WriteZipEntryAsync(archive, "../../etc/passwd.xml", sampleXml913);
                }

                zipSlipBytes = ms.ToArray();
            }

            var zipSlipResp = await PostMultipartUploadAsync(
                client,
                adminToken,
                "INPUT",
                ("evil.zip", zipSlipBytes, "application/zip"));

            zipSlipResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            zipSlipResp.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
            var zipSlipDoc = JsonDocument.Parse(await zipSlipResp.Content.ReadAsStringAsync());
            zipSlipDoc.RootElement.GetProperty("errorCode").GetString().Should().Be("ZIP_SLIP_DETECTED");

            var listResp = await SendWithBearerAsync(
                client,
                HttpMethod.Get,
                "/api/v1/invoices?direction=OUTPUT&search=00000913",
                adminToken);
            listResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var listDto = await listResp.Content.ReadFromJsonAsync<InvoiceListResponse>();
            listDto!.TotalCount.Should().BeGreaterThanOrEqualTo(1);
            listDto.TotalAmountSum.Should().BeGreaterThan(0m);
            listDto.Items.Should().Contain(i => i.Id == invoice913Id && i.HasXml && i.HasPdf);

            var xmlFileId = detail.Files.First(f => f.FileType == "XML").Id;
            var downloadResp = await SendWithBearerAsync(
                client,
                HttpMethod.Get,
                $"/api/v1/invoices/{invoice913Id}/files/{xmlFileId}/download",
                adminToken);
            downloadResp.StatusCode.Should().Be(HttpStatusCode.OK);
            downloadResp.Content.Headers.ContentType!.MediaType.Should().Be("application/xml");
            var downloadedBytes = await downloadResp.Content.ReadAsByteArrayAsync();
            downloadedBytes.Should().Equal(sampleXml913);

            var exportZipResp = await SendJsonWithBearerAsync(
                client,
                HttpMethod.Post,
                "/api/v1/invoices/export-zip",
                adminToken,
                new ExportZipRequest(new[] { invoice913Id, invoice914Id }));
            exportZipResp.StatusCode.Should().Be(HttpStatusCode.OK);
            exportZipResp.Content.Headers.ContentType!.MediaType.Should().Be("application/zip");
            var exportedZipBytes = await exportZipResp.Content.ReadAsByteArrayAsync();
            using (var zipMs = new MemoryStream(exportedZipBytes))
            using (var exportedArchive = new ZipArchive(zipMs, ZipArchiveMode.Read))
            {
                exportedArchive.Entries.Should().HaveCount(4);
                exportedArchive.Entries.Should().OnlyContain(e => e.FullName.Contains("/056169000243/"));
            }

            var retryResp = await SendWithBearerAsync(
                client,
                HttpMethod.Post,
                $"/api/v1/invoices/{invoice913Id}/retry-checks",
                adminToken);
            retryResp.StatusCode.Should().Be(HttpStatusCode.OK);

            var samplePdf915 = ReadSampleFile("2C26MYY_00000915.pdf");
            var sampleXml915 = ReadSampleFile("2C26MYY_00000915.xml");
            var pdf915Resp = await PostMultipartUploadAsync(
                client,
                adminToken,
                "OUTPUT",
                ("2C26MYY_00000915.pdf", samplePdf915, "application/pdf"));
            pdf915Resp.StatusCode.Should().Be(HttpStatusCode.OK);
            var pdf915Result = await pdf915Resp.Content.ReadFromJsonAsync<BatchUploadResponse>();
            var invoice915Id = pdf915Result!.Processed[0].InvoiceId;
            createdInvoiceIds.Add(invoice915Id);

            var badAttachResp = await PostAttachXmlAsync(client, adminToken, invoice915Id, "2C26MYY_00000913.xml", sampleXml913);
            badAttachResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var badAttachDoc = JsonDocument.Parse(await badAttachResp.Content.ReadAsStringAsync());
            badAttachDoc.RootElement.GetProperty("errorCode").GetString().Should().Be("INVOICE_KEY_MISMATCH");

            var goodAttachResp = await PostAttachXmlAsync(client, adminToken, invoice915Id, "2C26MYY_00000915.xml", sampleXml915);
            goodAttachResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var attached915 = await goodAttachResp.Content.ReadFromJsonAsync<InvoiceDetailDto>();
            attached915!.Files.Should().HaveCount(2);
            attached915.AuditChecks.Should().Contain(c => c.CheckCode == "PDF_CROSSCHECK" && c.Status == "PASS");

            var badDeleteResp = await SendJsonWithBearerAsync(
                client,
                HttpMethod.Delete,
                $"/api/v1/invoices/{scannedInvoiceId}",
                adminToken,
                new SoftDeleteInvoiceRequest("   "));
            badDeleteResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

            var deleteResp = await SendJsonWithBearerAsync(
                client,
                HttpMethod.Delete,
                $"/api/v1/invoices/{scannedInvoiceId}",
                adminToken,
                new SoftDeleteInvoiceRequest("Hóa đơn nhập nhầm kỳ kiểm thử"));
            deleteResp.StatusCode.Should().Be(HttpStatusCode.OK);

            var afterDeleteGet = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/invoices/{scannedInvoiceId}", adminToken);
            afterDeleteGet.StatusCode.Should().Be(HttpStatusCode.NotFound);

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var deletedRow = await db.Invoices.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(i => i.Id == scannedInvoiceId);
                deletedRow.Should().NotBeNull();
                deletedRow!.Deleted.Should().BeTrue();
                deletedRow.DeletedReason.Should().Be("Hóa đơn nhập nhầm kỳ kiểm thử");

                var hasSoftDeleteLog = await db.AuditLogs.AnyAsync(l =>
                    l.Action == "SOFT_DELETE" && l.EntityType == "Invoice" && l.EntityId == scannedInvoiceId.ToString());
                hasSoftDeleteLog.Should().BeTrue();
            }
        }
        finally
        {
            await CleanupInvoicesAndLogsAsync(
                createdInvoiceIds,
                Array.Empty<Guid>(),
                testUserId == Guid.Empty ? Array.Empty<Guid>() : new[] { testUserId },
                createdCacheTaxCodes);

            if (testCompanyId != Guid.Empty)
            {
                using var scope = _factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var compLogs = await db.AuditLogs.Where(l => l.CompanyId == testCompanyId).ToListAsync();
                db.AuditLogs.RemoveRange(compLogs);
                var comp = await db.Companies.FirstOrDefaultAsync(c => c.Id == testCompanyId);
                if (comp is not null)
                {
                    db.Companies.Remove(comp);
                }

                await db.SaveChangesAsync();
            }
        }
    }

    [IntegrationFact]
    public async Task Upload_SoftDelete_And_Reupload_Same_XmlPdf_Pair_With_Output_Direction_Should_Succeed_With_Only_Revocation_Unchecked()
    {
        using var client = _factory.CreateClient();

        Guid testCompanyId = Guid.Empty;
        Guid testUserId = Guid.Empty;
        var testEmail = $"reupload-e2e-{Guid.NewGuid():N}@local.test";
        var sampleXml913 = ReadSampleFile("2C26MYY_00000913.xml");
        var samplePdf913 = ReadSampleFile("2C26MYY_00000913.pdf");

        var createdInvoiceIds = new List<Guid>();
        var seededCache = false;

        try
        {
            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var hasher = scope.ServiceProvider.GetRequiredService<Application.Common.Interfaces.IPasswordHasher>();

                var company = new Company
                {
                    Id = Guid.NewGuid(),
                    Name = "HỘ KINH DOANH LẠI THỊ NGỌC LAN (Reupload Test)",
                    TaxCode = "056169000243",
                    LegacyTaxCode = "4201400541"
                };
                var user = new User
                {
                    Id = Guid.NewGuid(),
                    CompanyId = company.Id,
                    Email = testEmail,
                    PasswordHash = hasher.Hash("TestPass@123"),
                    FullName = "Reupload Test Admin",
                    Role = UserRole.ADMIN,
                    IsActive = true
                };
                db.Companies.Add(company);
                db.Users.Add(user);
                await db.SaveChangesAsync();
                testCompanyId = company.Id;
                testUserId = user.Id;

                var cachedPartner = await db.PartnerTaxCaches
                    .IgnoreQueryFilters()
                    .FirstOrDefaultAsync(p => p.TaxCode == "056169000243");
                if (cachedPartner is null || cachedPartner.Deleted)
                {
                    if (cachedPartner is null)
                    {
                        db.PartnerTaxCaches.Add(new PartnerTaxCache
                        {
                            TaxCode = "056169000243",
                            LegalName = "HỘ KINH DOANH LẠI THỊ NGỌC LAN",
                            Address = "Nha Trang",
                            RawResponseJson = "{}",
                            FetchedAt = DateTimeOffset.UtcNow
                        });
                    }
                    else
                    {
                        cachedPartner.Deleted = false;
                    }

                    await db.SaveChangesAsync();
                    seededCache = true;
                }
            }

            var adminToken = await LoginAndGetAccessTokenAsync(client, testEmail, "TestPass@123");

            var firstUploadResp = await PostMultipartUploadAsync(
                client,
                adminToken,
                "INPUT",
                ("2C26MYY_00000913.xml", sampleXml913, "application/xml"),
                ("2C26MYY_00000913.pdf", samplePdf913, "application/pdf"));

            firstUploadResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var firstUpload = await firstUploadResp.Content.ReadFromJsonAsync<BatchUploadResponse>();
            firstUpload.Should().NotBeNull();
            firstUpload!.TotalFilesReceived.Should().Be(2);
            firstUpload.Processed.Should().HaveCount(2);
            firstUpload.SkippedDuplicates.Should().BeEmpty();
            firstUpload.Rejected.Should().BeEmpty();
            firstUpload.Processed.Select(p => p.InvoiceId).Distinct().Should().HaveCount(1);

            var firstInvoiceId = firstUpload.Processed[0].InvoiceId;
            createdInvoiceIds.Add(firstInvoiceId);

            var deleteResp = await SendJsonWithBearerAsync(
                client,
                HttpMethod.Delete,
                $"/api/v1/invoices/{firstInvoiceId}",
                adminToken,
                new SoftDeleteInvoiceRequest("Tải nhầm chiều Đầu vào, cần tải lại sang Đầu ra"));

            deleteResp.StatusCode.Should().Be(HttpStatusCode.OK);

            var reuploadResp = await PostMultipartUploadAsync(
                client,
                adminToken,
                "OUTPUT",
                ("2C26MYY_00000913.xml", sampleXml913, "application/xml"),
                ("2C26MYY_00000913.pdf", samplePdf913, "application/pdf"));

            reuploadResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var reupload = await reuploadResp.Content.ReadFromJsonAsync<BatchUploadResponse>();
            reupload.Should().NotBeNull();
            reupload!.TotalFilesReceived.Should().Be(2);
            reupload.Processed.Should().HaveCount(2);
            reupload.SkippedDuplicates.Should().BeEmpty();
            reupload.Rejected.Should().BeEmpty();
            reupload.Processed.Select(p => p.InvoiceId).Distinct().Should().HaveCount(1);

            var secondInvoiceId = reupload.Processed[0].InvoiceId;
            secondInvoiceId.Should().NotBe(firstInvoiceId);
            createdInvoiceIds.Add(secondInvoiceId);
            reupload.Processed.Should().OnlyContain(p => p.AuditStatus == "WARNING");

            var detailResp = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/invoices/{secondInvoiceId}", adminToken);
            detailResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var detail = await detailResp.Content.ReadFromJsonAsync<InvoiceDetailDto>();
            detail.Should().NotBeNull();
            detail!.Direction.Should().Be("OUTPUT");
            detail.AuditStatus.Should().Be("WARNING");
            detail.InvoiceNumber.Should().Be("00000913");
            detail.Files.Should().HaveCount(2);
            detail.Files.Select(f => f.FileType).Should().BeEquivalentTo(new[] { "XML", "PDF" });
            detail.AuditChecks.Should().HaveCount(6);
            detail.AuditChecks.Where(c => c.CheckCode != "CA_CHAIN").Should().OnlyContain(c => c.Status == "PASS");
            var caChain = detail.AuditChecks.Should().ContainSingle(c => c.CheckCode == "CA_CHAIN").Subject;
            caChain.Status.Should().Be("WARNING");
            caChain.DetailsJson.Should().Contain("CA_REVOCATION_NOT_CHECKED");
            caChain.DetailsJson.Should().Contain("DISABLED_BY_CONFIG");

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var deletedInv = await db.Invoices.IgnoreQueryFilters().AsNoTracking().Include(i => i.Files).FirstAsync(i => i.Id == firstInvoiceId);
                var activeInv = await db.Invoices.AsNoTracking().Include(i => i.Files).FirstAsync(i => i.Id == secondInvoiceId);

                deletedInv.Deleted.Should().BeTrue();
                deletedInv.Direction.Should().Be(InvoiceDirection.INPUT);
                deletedInv.Files.Should().HaveCount(2);

                activeInv.Deleted.Should().BeFalse();
                activeInv.Direction.Should().Be(InvoiceDirection.OUTPUT);
                activeInv.AuditStatus.Should().Be(AuditStatus.WARNING);
                activeInv.Files.Should().HaveCount(2);
            }
        }
        finally
        {
            await CleanupInvoicesAndLogsAsync(
                createdInvoiceIds,
                Array.Empty<Guid>(),
                testUserId == Guid.Empty ? Array.Empty<Guid>() : new[] { testUserId },
                seededCache ? new[] { "056169000243" } : Array.Empty<string>());

            if (testCompanyId != Guid.Empty)
            {
                using var scope = _factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var compLogs = await db.AuditLogs.Where(l => l.CompanyId == testCompanyId).ToListAsync();
                db.AuditLogs.RemoveRange(compLogs);
                var comp = await db.Companies.FirstOrDefaultAsync(c => c.Id == testCompanyId);
                if (comp is not null)
                {
                    db.Companies.Remove(comp);
                }

                await db.SaveChangesAsync();
            }
        }
    }

    [IntegrationFact]
    public async Task GdtReconciliation_Should_Return_Three_Buckets_And_Persist_Session_For_Excel_And_Zip()
    {
        using var client = _factory.CreateClient();
        var adminToken = await LoginAndGetAccessTokenAsync(client, "admin@local.test", "ChangeMe@123");

        var createdInvoiceIds = new List<Guid>();
        var createdSessionIds = new List<Guid>();
        var tag = Random.Shared.Next(10000, 99999);

        try
        {
            Guid companyId;
            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                companyId = (await db.Users.FirstAsync(u => u.Email.ToLower() == "admin@local.test")).CompanyId;

                var invMatched = new Invoice
                {
                    CompanyId = companyId,
                    Direction = InvoiceDirection.INPUT,
                    TemplateCode = "1",
                    SerialCode = "C26REC",
                    InvoiceNumber = $"00{tag}1",
                    IssueDate = new DateOnly(2026, 10, 10),
                    SellerTaxCode = "0311111111",
                    SellerName = "Matched Vendor",
                    TotalBeforeTax = 1000000m,
                    TotalVat = 100000m,
                    TotalAmount = 1100000m,
                    LifecycleStatus = LifecycleStatus.ORIGINAL,
                    AuditStatus = AuditStatus.VERIFIED
                };

                var invAmountMismatch = new Invoice
                {
                    CompanyId = companyId,
                    Direction = InvoiceDirection.INPUT,
                    TemplateCode = "1",
                    SerialCode = "C26REC",
                    InvoiceNumber = $"00{tag}2",
                    IssueDate = new DateOnly(2026, 10, 12),
                    SellerTaxCode = "0311111111",
                    SellerName = "Mismatch Vendor",
                    TotalBeforeTax = 500000m,
                    TotalVat = 50000m,
                    TotalAmount = 550000m,
                    LifecycleStatus = LifecycleStatus.ORIGINAL,
                    AuditStatus = AuditStatus.VERIFIED
                };

                var invMissingInGdt = new Invoice
                {
                    CompanyId = companyId,
                    Direction = InvoiceDirection.INPUT,
                    TemplateCode = "1",
                    SerialCode = "C26REC",
                    InvoiceNumber = $"00{tag}3",
                    IssueDate = new DateOnly(2026, 10, 15),
                    SellerTaxCode = "0311111111",
                    SellerName = "Local Only Vendor",
                    TotalBeforeTax = 200000m,
                    TotalVat = 20000m,
                    TotalAmount = 220000m,
                    LifecycleStatus = LifecycleStatus.ORIGINAL,
                    AuditStatus = AuditStatus.VERIFIED
                };

                db.Invoices.AddRange(invMatched, invAmountMismatch, invMissingInGdt);
                await db.SaveChangesAsync();
                createdInvoiceIds.AddRange(new[] { invMatched.Id, invAmountMismatch.Id, invMissingInGdt.Id });
            }

            byte[] gdtExcelBytes;
            using (var wb = new XLWorkbook())
            {
                var ws = wb.Worksheets.Add("GDT");
                ws.Cell(1, 1).Value = "STT";
                ws.Cell(1, 2).Value = "Mẫu số";
                ws.Cell(1, 3).Value = "Ký hiệu hóa đơn";
                ws.Cell(1, 4).Value = "Số hóa đơn";
                ws.Cell(1, 5).Value = "Ngày lập";
                ws.Cell(1, 6).Value = "MST người bán";
                ws.Cell(1, 7).Value = "Tên người bán";
                ws.Cell(1, 8).Value = "Tổng tiền chưa thuế";
                ws.Cell(1, 9).Value = "Tổng tiền thuế";
                ws.Cell(1, 10).Value = "Tổng tiền thanh toán";

                ws.Cell(2, 1).Value = 1;
                ws.Cell(2, 2).Value = "1";
                ws.Cell(2, 3).Value = "C26REC";
                ws.Cell(2, 4).Value = $"00{tag}1";
                ws.Cell(2, 5).Value = "10/10/2026";
                ws.Cell(2, 6).Value = "0311111111";
                ws.Cell(2, 7).Value = "Matched Vendor";
                ws.Cell(2, 8).Value = 1000000m;
                ws.Cell(2, 9).Value = 100000m;
                ws.Cell(2, 10).Value = 1100000m;

                ws.Cell(3, 1).Value = 2;
                ws.Cell(3, 2).Value = "1";
                ws.Cell(3, 3).Value = "C26REC";
                ws.Cell(3, 4).Value = $"00{tag}2";
                ws.Cell(3, 5).Value = "12/10/2026";
                ws.Cell(3, 6).Value = "0311111111";
                ws.Cell(3, 7).Value = "Mismatch Vendor";
                ws.Cell(3, 8).Value = 545455m;
                ws.Cell(3, 9).Value = 54545m;
                ws.Cell(3, 10).Value = 600000m;

                ws.Cell(4, 1).Value = 3;
                ws.Cell(4, 2).Value = "1";
                ws.Cell(4, 3).Value = "C26REC";
                ws.Cell(4, 4).Value = $"00{tag}9";
                ws.Cell(4, 5).Value = "18/10/2026";
                ws.Cell(4, 6).Value = "0322222222";
                ws.Cell(4, 7).Value = "GDT Only Vendor";
                ws.Cell(4, 8).Value = 900000m;
                ws.Cell(4, 9).Value = 99000m;
                ws.Cell(4, 10).Value = 999000m;

                using var ms = new MemoryStream();
                wb.SaveAs(ms);
                gdtExcelBytes = ms.ToArray();
            }

            using var content = new MultipartFormDataContent();
            content.Add(new StringContent("INPUT"), "direction");
            content.Add(new StringContent("2026-10-01"), "periodFrom");
            content.Add(new StringContent("2026-10-31"), "periodTo");
            var filePart = new ByteArrayContent(gdtExcelBytes);
            filePart.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            content.Add(filePart, "file", "gdt_oct_2026.xlsx");

            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/reconciliation/run") { Content = content };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            var resp = await client.SendAsync(req);

            resp.StatusCode.Should().Be(HttpStatusCode.OK);
            var result = await resp.Content.ReadFromJsonAsync<ReconciliationRunResponse>();
            result.Should().NotBeNull();
            createdSessionIds.Add(result!.SessionId);

            result.SourceFormat.Should().Be("GDT_EXCEL");
            result.Matched.Should().HaveCount(1);
            result.Matched[0].InvoiceNumber.Should().Be($"00{tag}1");

            result.MissingInInternal.Should().HaveCount(1);
            result.MissingInInternal[0].InvoiceNumber.Should().Be($"00{tag}9");

            result.MissingOrMismatchInGdt.Should().Contain(m => m.InvoiceNumber == $"00{tag}2" && m.ReasonCode == "AMOUNT_MISMATCH");
            result.MissingOrMismatchInGdt.Should().Contain(m => m.InvoiceNumber == $"00{tag}3" && m.ReasonCode == "MISSING_IN_GDT");

            var getSessionResp = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/reconciliation/sessions/{result.SessionId}", adminToken);
            getSessionResp.StatusCode.Should().Be(HttpStatusCode.OK);

            var sampleXml913 = ReadSampleFile("2C26MYY_00000913.xml");
            byte[] gdtZipBytes;
            using (var zipMs = new MemoryStream())
            {
                using (var archive = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
                {
                    await WriteZipEntryAsync(archive, "2C26MYY_00000913.xml", sampleXml913);
                }

                gdtZipBytes = zipMs.ToArray();
            }

            using var zipContent = new MultipartFormDataContent();
            zipContent.Add(new StringContent("OUTPUT"), "direction");
            zipContent.Add(new StringContent("2026-10-01"), "periodFrom");
            zipContent.Add(new StringContent("2026-10-31"), "periodTo");
            var zipPart = new ByteArrayContent(gdtZipBytes);
            zipPart.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            zipContent.Add(zipPart, "file", "gdt_export.zip");

            using var zipReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/reconciliation/run") { Content = zipContent };
            zipReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            var zipResp = await client.SendAsync(zipReq);
            zipResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var zipRecResult = await zipResp.Content.ReadFromJsonAsync<ReconciliationRunResponse>();
            createdSessionIds.Add(zipRecResult!.SessionId);
            zipRecResult.SourceFormat.Should().Be("GDT_ZIP_XML");
            zipRecResult.Summary.GdtTotalCount.Should().Be(1);
        }
        finally
        {
            await CleanupInvoicesAndLogsAsync(createdInvoiceIds, createdSessionIds, Array.Empty<Guid>(), Array.Empty<string>());
        }
    }

    [IntegrationFact]
    public async Task ReportsSummary_PriceAnomalies_CertExpiryAlerts_And_ExcelExport_Should_Work_Correctly()
    {
        using var client = _factory.CreateClient();
        var adminToken = await LoginAndGetAccessTokenAsync(client, "admin@local.test", "ChangeMe@123");

        var createdInvoiceIds = new List<Guid>();
        var tag = Random.Shared.Next(10000, 99999);

        try
        {
            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var companyId = (await db.Users.FirstAsync(u => u.Email.ToLower() == "admin@local.test")).CompanyId;

                var baselineInv = new Invoice
                {
                    CompanyId = companyId,
                    Direction = InvoiceDirection.INPUT,
                    TemplateCode = "1",
                    SerialCode = "C26RPT",
                    InvoiceNumber = $"B{tag}1",
                    IssueDate = new DateOnly(2026, 7, 15),
                    SellerTaxCode = "0399998888",
                    SellerName = "Price Spike Vendor",
                    TotalBeforeTax = 100000m,
                    TotalVat = 10000m,
                    TotalAmount = 110000m,
                    LifecycleStatus = LifecycleStatus.ORIGINAL,
                    AuditStatus = AuditStatus.VERIFIED,
                    Items = new List<InvoiceItem>
                    {
                        new()
                        {
                            LineNo = 1,
                            ItemName = $"Giấy in A4 {tag}",
                            Unit = "Ram",
                            Quantity = 1m,
                            UnitPrice = 100000m,
                            LineTotal = 100000m
                        }
                    }
                };

                var spikedInv = new Invoice
                {
                    CompanyId = companyId,
                    Direction = InvoiceDirection.INPUT,
                    TemplateCode = "1",
                    SerialCode = "C26RPT",
                    InvoiceNumber = $"C{tag}2",
                    IssueDate = new DateOnly(2026, 8, 10),
                    SellerTaxCode = "0399998888",
                    SellerName = "Price Spike Vendor",
                    TotalBeforeTax = 150000m,
                    TotalVat = 15000m,
                    TotalAmount = 165000m,
                    LifecycleStatus = LifecycleStatus.ORIGINAL,
                    AuditStatus = AuditStatus.VERIFIED,
                    Items = new List<InvoiceItem>
                    {
                        new()
                        {
                            LineNo = 1,
                            ItemName = $"Giấy in A4 {tag}",
                            Unit = "Ram",
                            Quantity = 1m,
                            UnitPrice = 150000m,
                            LineTotal = 150000m
                        }
                    }
                };

                var replacedInv = new Invoice
                {
                    CompanyId = companyId,
                    Direction = InvoiceDirection.INPUT,
                    TemplateCode = "1",
                    SerialCode = "C26RPT",
                    InvoiceNumber = $"R{tag}3",
                    IssueDate = new DateOnly(2026, 8, 11),
                    SellerTaxCode = "0399998888",
                    SellerName = "Price Spike Vendor",
                    TotalBeforeTax = 900000m,
                    TotalVat = 90000m,
                    TotalAmount = 990000m,
                    LifecycleStatus = LifecycleStatus.REPLACED,
                    AuditStatus = AuditStatus.VERIFIED
                };

                var warningInv = new Invoice
                {
                    CompanyId = companyId,
                    Direction = InvoiceDirection.INPUT,
                    TemplateCode = "1",
                    SerialCode = "C26RPT",
                    InvoiceNumber = $"W{tag}4",
                    IssueDate = new DateOnly(2026, 8, 12),
                    SellerTaxCode = "0399998888",
                    SellerName = "Price Spike Vendor",
                    TotalBeforeTax = 50000m,
                    TotalVat = 5000m,
                    TotalAmount = 55000m,
                    LifecycleStatus = LifecycleStatus.ORIGINAL,
                    AuditStatus = AuditStatus.WARNING
                };

                var expiringDate = DateTimeOffset.UtcNow.AddDays(10);
                var expiringThumbprint = $"TESTTHUMB{tag}";
                var outgoingCertInv = new Invoice
                {
                    CompanyId = companyId,
                    Direction = InvoiceDirection.OUTPUT,
                    TemplateCode = "2",
                    SerialCode = "C26CRT",
                    InvoiceNumber = $"O{tag}5",
                    IssueDate = new DateOnly(2026, 8, 14),
                    SellerTaxCode = "056169000243",
                    SellerName = "Our Company",
                    TotalBeforeTax = 200000m,
                    TotalVat = 0m,
                    TotalAmount = 200000m,
                    LifecycleStatus = LifecycleStatus.ORIGINAL,
                    AuditStatus = AuditStatus.VERIFIED,
                    AuditChecks = new List<AuditCheck>
                    {
                        new()
                        {
                            CheckCode = AuditCheckCode.SIGNATURE,
                            Status = AuditCheckStatus.PASS,
                            Message = "Valid signature",
                            DetailsJson = JsonSerializer.Serialize(new
                            {
                                certThumbprint = expiringThumbprint,
                                certSerialNumber = $"SER{tag}",
                                certSubject = "CN=TEST EXPIRING CERT",
                                certCommonName = "TEST EXPIRING CERT",
                                certNotAfterUtc = expiringDate.ToString("O", CultureInfo.InvariantCulture)
                            })
                        }
                    }
                };

                db.Invoices.AddRange(baselineInv, spikedInv, replacedInv, warningInv, outgoingCertInv);
                await db.SaveChangesAsync();
                createdInvoiceIds.AddRange(new[] { baselineInv.Id, spikedInv.Id, replacedInv.Id, warningInv.Id, outgoingCertInv.Id });
            }

            var summaryResp = await SendWithBearerAsync(
                client,
                HttpMethod.Get,
                "/api/v1/reports/summary?direction=INPUT&fromDate=2026-08-01&toDate=2026-08-31",
                adminToken);

            summaryResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var summary = await summaryResp.Content.ReadFromJsonAsync<ReportSummaryResponse>();
            summary.Should().NotBeNull();

            summary!.TotalInvoices.Should().Be(2);
            summary.TotalAmount.Should().Be(220000m);

            summary.PriceAnomalies.Should().Contain(a =>
                a.ItemName == $"Giấy in A4 {tag}" &&
                a.CurrentUnitPrice == 150000m &&
                a.BaselineAveragePrice == 100000m &&
                a.SpikePercent == 50m);

            summary.ExpiringCertAlerts.Should().Contain(c =>
                c.CertificateThumbprint == $"TESTTHUMB{tag}" &&
                c.AlertThresholdDays == 14 &&
                c.Severity == "HIGH");

            var excelResp = await SendWithBearerAsync(
                client,
                HttpMethod.Get,
                "/api/v1/reports/export-excel?direction=INPUT&fromDate=2026-08-01&toDate=2026-08-31&onlyVerified=true",
                adminToken);

            excelResp.StatusCode.Should().Be(HttpStatusCode.OK);
            excelResp.Content.Headers.ContentType!.MediaType.Should()
                .Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            var exportedFileName = excelResp.Content.Headers.ContentDisposition?.FileNameStar
                                   ?? excelResp.Content.Headers.ContentDisposition?.FileName?.Trim('"');
            exportedFileName.Should().StartWith("BangKeHoaDon_DauVao_20260801-20260831_DaXacThuc_");
            exportedFileName.Should().EndWith(".xlsx");

            var excelBytes = await excelResp.Content.ReadAsByteArrayAsync();
            using var ms = new MemoryStream(excelBytes);
            using var wb = new XLWorkbook(ms);
            var ws = wb.Worksheet("BangKeHoaDon");
            ws.Cell(6, 5).GetString().Should().Be($"C{tag}2");
            ws.Cell(7, 1).GetString().Should().Be("TỔNG CỘNG (VND)");
            ws.Cell(7, ClosedXmlReportService.LastVndColumn).GetValue<decimal>().Should().Be(165000m);
        }
        finally
        {
            await CleanupInvoicesAndLogsAsync(createdInvoiceIds, Array.Empty<Guid>(), Array.Empty<Guid>(), Array.Empty<string>());
        }
    }

    [IntegrationFact]
    public async Task RetryChecks_And_AttachXml_Should_Supersede_Previous_Runs_And_Expose_Audit_History()
    {
        using var client = _factory.CreateClient();

        Guid testCompanyId = Guid.Empty;
        Guid testUserId = Guid.Empty;
        var testEmail = $"audit-history-{Guid.NewGuid():N}@local.test";
        var createdInvoiceIds = new List<Guid>();
        var createdCacheTaxCodes = new List<string>();

        try
        {
            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var hasher = scope.ServiceProvider.GetRequiredService<Application.Common.Interfaces.IPasswordHasher>();
                var company = new Company
                {
                    Id = Guid.NewGuid(),
                    Name = "Audit History Test Company",
                    TaxCode = "056169000243",
                    LegacyTaxCode = "4201400541"
                };
                var user = new User
                {
                    Id = Guid.NewGuid(),
                    CompanyId = company.Id,
                    Email = testEmail,
                    PasswordHash = hasher.Hash("TestPass@123"),
                    FullName = "Audit History Admin",
                    Role = UserRole.ADMIN,
                    IsActive = true
                };
                db.Companies.Add(company);
                db.Users.Add(user);
                await db.SaveChangesAsync();
                testCompanyId = company.Id;
                testUserId = user.Id;
            }

            var adminToken = await LoginAndGetAccessTokenAsync(client, testEmail, "TestPass@123");
            await SeedPartnerTaxCacheAsync("056169000243", "HỘ KINH DOANH LẠI THỊ NGỌC LAN");
            createdCacheTaxCodes.Add("056169000243");

            var pairResp = await PostMultipartUploadAsync(
                client,
                adminToken,
                "OUTPUT",
                ("2C26MYY_00000913.xml", ReadSampleFile("2C26MYY_00000913.xml"), "application/xml"),
                ("2C26MYY_00000913.pdf", ReadSampleFile("2C26MYY_00000913.pdf"), "application/pdf"));
            pairResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var pairResult = await pairResp.Content.ReadFromJsonAsync<BatchUploadResponse>();
            var pairedInvoiceId = pairResult!.Processed.Select(p => p.InvoiceId).Distinct().Single();
            createdInvoiceIds.Add(pairedInvoiceId);

            int runNoAfterUpload;
            int checksAfterUpload;
            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var uploadedChecks = await db.AuditChecks.IgnoreQueryFilters().AsNoTracking()
                    .Where(c => c.InvoiceId == pairedInvoiceId)
                    .ToListAsync();
                uploadedChecks.Where(c => !c.Deleted).Should().HaveCount(6);
                runNoAfterUpload = uploadedChecks.Max(c => c.RunNo);
                checksAfterUpload = uploadedChecks.Count;
            }

            for (var attempt = 0; attempt < 2; attempt++)
            {
                var retryResp = await SendWithBearerAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/v1/invoices/{pairedInvoiceId}/retry-checks",
                    adminToken);
                retryResp.StatusCode.Should().Be(HttpStatusCode.OK);
            }

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var allChecks = await db.AuditChecks.IgnoreQueryFilters().AsNoTracking()
                    .Where(c => c.InvoiceId == pairedInvoiceId)
                    .ToListAsync();
                var activeChecks = allChecks.Where(c => !c.Deleted).ToList();
                var currentRunSize = activeChecks.Count;

                currentRunSize.Should().Be(6);
                activeChecks.Select(c => c.CheckCode).Should().OnlyHaveUniqueItems();
                activeChecks.Should().OnlyContain(c => c.RunNo == runNoAfterUpload + 2);
                allChecks.Should().HaveCount(checksAfterUpload + currentRunSize * 2);
                allChecks.Where(c => c.Deleted).Should().HaveCount(checksAfterUpload + currentRunSize)
                    .And.OnlyContain(c => c.RunNo <= runNoAfterUpload + 1 && c.UpdatedDate != null && c.UpdatedUser == testUserId);

                var invoiceRow = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == pairedInvoiceId);
                invoiceRow.CreatedUser.Should().Be(testUserId);
            }

            var detailResp = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/invoices/{pairedInvoiceId}", adminToken);
            var detail = await detailResp.Content.ReadFromJsonAsync<InvoiceDetailDto>();
            detail!.AuditChecks.Should().HaveCount(6);
            detail.AuditChecks.Select(c => c.CheckCode).Should().OnlyHaveUniqueItems();

            var historyResp = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/invoices/{pairedInvoiceId}/audit-history", adminToken);
            historyResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var history = await historyResp.Content.ReadFromJsonAsync<InvoiceAuditHistoryDto>();
            history!.Runs.Select(r => r.RunNo).Should().BeInDescendingOrder();
            history.Runs[0].RunNo.Should().Be(runNoAfterUpload + 2);
            history.Runs[0].ContainsCurrentChecks.Should().BeTrue();
            history.Runs[0].Checks.Should().HaveCount(6).And.OnlyContain(c => c.IsCurrent && c.SupersededAt == null);
            history.Runs[1].RunNo.Should().Be(runNoAfterUpload + 1);
            history.Runs[1].Checks.Should().HaveCount(6);
            history.Runs.Skip(1).Should().OnlyContain(r => !r.ContainsCurrentChecks);
            history.Runs.Skip(1).SelectMany(r => r.Checks).Should().OnlyContain(c => !c.IsCurrent && c.SupersededAt != null);
            history.Runs.Sum(r => r.Checks.Count).Should().Be(checksAfterUpload + 12);

            var pdfOnlyResp = await PostMultipartUploadAsync(
                client,
                adminToken,
                "OUTPUT",
                ("2C26MYY_00000914.pdf", ReadSampleFile("2C26MYY_00000914.pdf"), "application/pdf"));
            var pdfOnlyResult = await pdfOnlyResp.Content.ReadFromJsonAsync<BatchUploadResponse>();
            pdfOnlyResult!.Processed[0].AuditStatus.Should().Be("PENDING_XML");
            var pendingInvoiceId = pdfOnlyResult.Processed[0].InvoiceId;
            createdInvoiceIds.Add(pendingInvoiceId);

            var attachResp = await PostAttachXmlAsync(
                client,
                adminToken,
                pendingInvoiceId,
                "2C26MYY_00000914.xml",
                ReadSampleFile("2C26MYY_00000914.xml"));
            attachResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var attached = await attachResp.Content.ReadFromJsonAsync<InvoiceDetailDto>();
            attached!.AuditChecks.Should().HaveCount(6);
            attached.Items.Should().NotBeEmpty();

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var pendingChecks = await db.AuditChecks.IgnoreQueryFilters().AsNoTracking()
                    .Where(c => c.InvoiceId == pendingInvoiceId)
                    .ToListAsync();
                pendingChecks.Should().ContainSingle(c => c.Deleted && c.RunNo == 1 && c.CheckCode == AuditCheckCode.PDF_CROSSCHECK);
                pendingChecks.Where(c => !c.Deleted).Should().HaveCount(6).And.OnlyContain(c => c.RunNo == 2);
            }

            var attachedHistoryResp = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/invoices/{pendingInvoiceId}/audit-history", adminToken);
            var attachedHistory = await attachedHistoryResp.Content.ReadFromJsonAsync<InvoiceAuditHistoryDto>();
            attachedHistory!.Runs.Select(r => r.RunNo).Should().Equal(2, 1);
        }
        finally
        {
            await CleanupInvoicesAndLogsAsync(
                createdInvoiceIds,
                Array.Empty<Guid>(),
                testUserId == Guid.Empty ? Array.Empty<Guid>() : new[] { testUserId },
                createdCacheTaxCodes);

            if (testCompanyId != Guid.Empty)
            {
                using var scope = _factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var compLogs = await db.AuditLogs.Where(l => l.CompanyId == testCompanyId).ToListAsync();
                db.AuditLogs.RemoveRange(compLogs);
                var comp = await db.Companies.FirstOrDefaultAsync(c => c.Id == testCompanyId);
                if (comp is not null)
                {
                    db.Companies.Remove(comp);
                }

                await db.SaveChangesAsync();
            }
        }
    }

    [IntegrationFact]
    public async Task AdminEndpoints_DataMasking_For_Owner_And_Swagger_Spec_Should_Work()
    {
        using var client = _factory.CreateClient();
        var adminToken = await LoginAndGetAccessTokenAsync(client, "admin@local.test", "ChangeMe@123");

        var createdInvoiceIds = new List<Guid>();
        var createdUserIds = new List<Guid>();
        var ownerEmail = $"owner-mask-{Guid.NewGuid():N}@local.test";
        CompanyProfileDto? originalCompany = null;

        try
        {
            var getCompanyResp = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/admin/company", adminToken);
            getCompanyResp.StatusCode.Should().Be(HttpStatusCode.OK);
            originalCompany = await getCompanyResp.Content.ReadFromJsonAsync<CompanyProfileDto>();
            originalCompany.Should().NotBeNull();

            var updateCompanyResp = await SendJsonWithBearerAsync(
                client,
                HttpMethod.Put,
                "/api/v1/admin/company",
                adminToken,
                new UpdateCompanyRequest(
                    Name: originalCompany!.Name,
                    TaxCode: originalCompany.TaxCode,
                    LegacyTaxCode: originalCompany.LegacyTaxCode,
                    Address: "Updated Integration Address",
                    Settings: new CompanySettingsDto(1m, 15m, new[] { 30, 14, 7 }, MaskSensitiveFieldsForOwner: true)));
            updateCompanyResp.StatusCode.Should().Be(HttpStatusCode.OK);

            var createOwnerResp = await SendJsonWithBearerAsync(
                client,
                HttpMethod.Post,
                "/api/v1/admin/users",
                adminToken,
                new CreateUserRequest(ownerEmail, "OwnerPass@123", "Company Owner", UserRole.OWNER));
            createOwnerResp.StatusCode.Should().Be(HttpStatusCode.Created);
            var ownerDto = await createOwnerResp.Content.ReadFromJsonAsync<UserDto>();
            createdUserIds.Add(ownerDto!.Id);

            var patchOwnerResp = await SendJsonWithBearerAsync(
                client,
                HttpMethod.Patch,
                $"/api/v1/admin/users/{ownerDto.Id}",
                adminToken,
                new UpdateUserRequest("Company Owner Updated", null, true, null));
            patchOwnerResp.StatusCode.Should().Be(HttpStatusCode.OK);

            var ownerToken = await LoginAndGetAccessTokenAsync(client, ownerEmail, "OwnerPass@123");
            var ownerAdminCheck = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/admin/audit-logs", ownerToken);
            ownerAdminCheck.StatusCode.Should().Be(HttpStatusCode.Forbidden);

            Guid sensitiveInvoiceId;
            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var companyId = (await db.Users.FirstAsync(u => u.Email.ToLower() == "admin@local.test")).CompanyId;
                var inv = new Invoice
                {
                    CompanyId = companyId,
                    Direction = InvoiceDirection.INPUT,
                    TemplateCode = "2",
                    SerialCode = "C26MSK",
                    InvoiceNumber = $"MK{Random.Shared.Next(10000, 99999)}",
                    IssueDate = new DateOnly(2026, 11, 1),
                    SellerTaxCode = "056169000243",
                    SellerName = "Hộ kinh doanh cá nhân",
                    SellerBankAccount = "19034567890123",
                    BuyerTaxCode = "012345678901",
                    TotalAmount = 100000m,
                    LifecycleStatus = LifecycleStatus.ORIGINAL,
                    AuditStatus = AuditStatus.VERIFIED
                };
                db.Invoices.Add(inv);
                await db.SaveChangesAsync();
                sensitiveInvoiceId = inv.Id;
                createdInvoiceIds.Add(sensitiveInvoiceId);
            }

            var ownerDetailResp = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/invoices/{sensitiveInvoiceId}", ownerToken);
            ownerDetailResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var ownerDetail = await ownerDetailResp.Content.ReadFromJsonAsync<InvoiceDetailDto>();
            ownerDetail!.SellerTaxCode.Should().Be("056******243");
            ownerDetail.BuyerTaxCode.Should().Be("012******901");
            ownerDetail.SellerBankAccount.Should().Be("**********0123");

            var adminDetailResp = await SendWithBearerAsync(client, HttpMethod.Get, $"/api/v1/invoices/{sensitiveInvoiceId}", adminToken);
            adminDetailResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var adminDetail = await adminDetailResp.Content.ReadFromJsonAsync<InvoiceDetailDto>();
            adminDetail!.SellerTaxCode.Should().Be("056169000243");
            adminDetail.SellerBankAccount.Should().Be("19034567890123");

            var logsResp = await SendWithBearerAsync(client, HttpMethod.Get, "/api/v1/admin/audit-logs?action=CONFIG_UPDATE&page=1&pageSize=10", adminToken);
            logsResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var logs = await logsResp.Content.ReadFromJsonAsync<AuditLogListResponse>();
            logs!.TotalCount.Should().BeGreaterThanOrEqualTo(1);

            var swaggerResp = await client.GetAsync("/swagger/v1/swagger.json");
            swaggerResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var swaggerJson = await swaggerResp.Content.ReadAsStringAsync();
            swaggerJson.Should().Contain("/api/v1/invoices/upload");
            swaggerJson.Should().Contain("/api/v1/invoices/{id}/attach-xml");
            swaggerJson.Should().Contain("/api/v1/invoices/{id}/manual-key");
            swaggerJson.Should().Contain("/api/v1/invoices/{id}/retry-checks");
            swaggerJson.Should().Contain("/api/v1/invoices/export-zip");
            swaggerJson.Should().Contain("/api/v1/reconciliation/run");
            swaggerJson.Should().Contain("/api/v1/reports/summary");
            swaggerJson.Should().Contain("/api/v1/reports/export-excel");
            swaggerJson.Should().Contain("/api/v1/admin/company");
            swaggerJson.Should().Contain("/api/v1/admin/users");
            swaggerJson.Should().Contain("/api/v1/admin/audit-logs");
        }
        finally
        {
            if (originalCompany is not null)
            {
                using var scope = _factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var company = await db.Companies.FirstOrDefaultAsync(c => c.Id == originalCompany.Id);
                if (company is not null)
                {
                    company.Address = originalCompany.Address;
                    await db.SaveChangesAsync();
                }
            }

            await CleanupInvoicesAndLogsAsync(createdInvoiceIds, Array.Empty<Guid>(), createdUserIds, Array.Empty<string>());
        }
    }

    private async Task SeedPartnerTaxCacheAsync(string taxCode, string legalName)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var existing = await db.PartnerTaxCaches.IgnoreQueryFilters().FirstOrDefaultAsync(p => p.TaxCode == taxCode);
        if (existing is null)
        {
            db.PartnerTaxCaches.Add(new PartnerTaxCache
            {
                TaxCode = taxCode,
                LegalName = legalName,
                Address = "Nha Trang",
                RawResponseJson = "{}",
                FetchedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }
        else if (existing.Deleted)
        {
            existing.Deleted = false;
            await db.SaveChangesAsync();
        }
    }

    private async Task CleanupInvoicesAndLogsAsync(
        IReadOnlyCollection<Guid> invoiceIds,
        IReadOnlyCollection<Guid> sessionIds,
        IReadOnlyCollection<Guid> userIds,
        IReadOnlyCollection<string> cacheTaxCodes)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (invoiceIds.Count > 0)
        {
            var idStrings = invoiceIds.Select(id => id.ToString()).ToList();
            var logs = await db.AuditLogs.Where(l => l.EntityId != null && idStrings.Contains(l.EntityId)).ToListAsync();
            db.AuditLogs.RemoveRange(logs);

            var invoices = await db.Invoices.Where(i => invoiceIds.Contains(i.Id)).ToListAsync();
            db.Invoices.RemoveRange(invoices);
        }

        if (sessionIds.Count > 0)
        {
            var sessionIdStrings = sessionIds.Select(id => id.ToString()).ToList();
            var sessionLogs = await db.AuditLogs.Where(l => l.EntityId != null && sessionIdStrings.Contains(l.EntityId)).ToListAsync();
            db.AuditLogs.RemoveRange(sessionLogs);

            var sessions = await db.ReconciliationSessions.Where(s => sessionIds.Contains(s.Id)).ToListAsync();
            db.ReconciliationSessions.RemoveRange(sessions);
        }

        if (userIds.Count > 0)
        {
            var userIdStrings = userIds.Select(id => id.ToString()).ToList();
            var userLogs = await db.AuditLogs
                .Where(l => (l.UserId.HasValue && userIds.Contains(l.UserId.Value)) ||
                            (l.EntityId != null && userIdStrings.Contains(l.EntityId)))
                .ToListAsync();
            db.AuditLogs.RemoveRange(userLogs);

            var users = await db.Users.Where(u => userIds.Contains(u.Id)).ToListAsync();
            db.Users.RemoveRange(users);
        }

        if (cacheTaxCodes.Count > 0)
        {
            var caches = await db.PartnerTaxCaches.Where(c => cacheTaxCodes.Contains(c.TaxCode)).ToListAsync();
            db.PartnerTaxCaches.RemoveRange(caches);
        }

        await db.SaveChangesAsync();
    }

    private static byte[] ReadSampleFile(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "sample-data", fileName);
            if (File.Exists(candidate))
            {
                return File.ReadAllBytes(candidate);
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException($"Sample data file '{fileName}' was not found.");
    }

    private static async Task WriteZipEntryAsync(ZipArchive archive, string entryName, byte[] data)
    {
        var entry = archive.CreateEntry(entryName);
        await using var s = entry.Open();
        await s.WriteAsync(data);
    }

    private static byte[] CreateBlankScannedPdf()
    {
        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        var offsets = new List<int>();
        void AddObject(int id, string body)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{id} 0 obj\n{body}\nendobj\n");
        }

        AddObject(1, "<< /Type /Catalog /Pages 2 0 R >>");
        AddObject(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        AddObject(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>");
        AddObject(4, "<< /Length 0 >>\nstream\n\nendstream");

        var xrefOffset = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            sb.Append($"{offset:D10} 00000 n \n");
        }

        sb.Append($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static async Task<string> LoginAndGetAccessTokenAsync(HttpClient client, string email, string password)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password));
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await resp.Content.ReadFromJsonAsync<LoginResponse>();
        return dto!.AccessToken;
    }

    private static Task<HttpResponseMessage> PostMultipartUploadAsync(
        HttpClient client,
        string token,
        string direction,
        params (string FileName, byte[] Content, string ContentType)[] files)
    {
        var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(direction), "direction");
        foreach (var (fileName, content, contentType) in files)
        {
            var part = new ByteArrayContent(content);
            part.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            multipart.Add(part, "files", fileName);
        }

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/invoices/upload") { Content = multipart };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(req);
    }

    private static Task<HttpResponseMessage> PostAttachXmlAsync(
        HttpClient client,
        string token,
        Guid invoiceId,
        string fileName,
        byte[] content)
    {
        var multipart = new MultipartFormDataContent();
        var part = new ByteArrayContent(content);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        multipart.Add(part, "file", fileName);

        var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/invoices/{invoiceId}/attach-xml") { Content = multipart };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(req);
    }

    private static Task<HttpResponseMessage> SendWithBearerAsync(HttpClient client, HttpMethod method, string url, string token)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(req);
    }

    private static Task<HttpResponseMessage> SendJsonWithBearerAsync<T>(
        HttpClient client,
        HttpMethod method,
        string url,
        string token,
        T payload)
    {
        var req = new HttpRequestMessage(method, url)
        {
            Content = JsonContent.Create(payload)
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(req);
    }
}
