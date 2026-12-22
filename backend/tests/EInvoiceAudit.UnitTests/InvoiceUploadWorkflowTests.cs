using System.Collections;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Application.Features.Upload;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.Logging.Abstractions;

namespace EInvoiceAudit.UnitTests;

public class InvoiceUploadWorkflowTests
{
    private static readonly byte[] SampleXmlBytes = Encoding.UTF8.GetBytes(
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><HDon><DLHDon Id=\"LK-100\"><TTChung><KHMSHDon>2</KHMSHDon><KHHDon>C26MGL</KHHDon><SHDon>00090913</SHDon></TTChung></DLHDon></HDon>");

    private static readonly byte[] OldTamperedPdfBytes = Encoding.ASCII.GetBytes("%PDF-1.4\nOLD_TAMPERED_PDF");
    private static readonly byte[] LatestValidPdfBytes = Encoding.ASCII.GetBytes("%PDF-1.4\nLATEST_VALID_PDF");

    [Fact]
    public async Task UploadBatchAsync_Xml_With_Different_Direction_Should_Reject_And_Not_Overwrite_Existing_Direction()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        var storage = new InMemoryFileStorage();

        var existingInvoice = CreateExistingInvoice(companyId, InvoiceDirection.INPUT, hasXml: false);
        existingInvoice.Files.Add(new InvoiceFile
        {
            Id = Guid.NewGuid(),
            InvoiceId = existingInvoice.Id,
            Invoice = existingInvoice,
            FileType = InvoiceFileType.PDF,
            OriginalFilename = "old.pdf",
            ObjectKey = "pdf/old.pdf",
            Sha256Hash = "pdf-old-hash",
            FileSizeBytes = 100,
            UploadedBy = userId,
            UploadedAt = DateTimeOffset.UtcNow.AddMinutes(-10)
        });
        db.InvoicesList.Add(existingInvoice);
        db.InvoiceFilesList.AddRange(existingInvoice.Files);

        var service = CreateUploadService(db, storage, companyId, userId);

        var singleAct = () => service.UploadBatchAsync(
            new[] { new UploadFileInput("2C26MGL_00090913.xml", SampleXmlBytes) },
            InvoiceDirection.OUTPUT);

        var ex = (await singleAct.Should().ThrowAsync<DomainException>()).Which;
        ex.ErrorCode.Should().Be(InvoiceUploadService.DirectionMismatchErrorCode);
        ex.StatusCode.Should().Be(409);
        existingInvoice.Direction.Should().Be(InvoiceDirection.INPUT);
        storage.Objects.Should().BeEmpty();

        var batchResponse = await service.UploadBatchAsync(
            new[]
            {
                new UploadFileInput("2C26MGL_00090913.xml", SampleXmlBytes),
                new UploadFileInput("latest.pdf", LatestValidPdfBytes)
            },
            InvoiceDirection.OUTPUT);

        batchResponse.Processed.Should().BeEmpty();
        batchResponse.Rejected.Should().HaveCount(2);
        batchResponse.Rejected.Should().OnlyContain(r => r.ErrorCode == InvoiceUploadService.DirectionMismatchErrorCode);
        existingInvoice.Direction.Should().Be(InvoiceDirection.INPUT);
        storage.Objects.Should().BeEmpty();
    }

    [Fact]
    public async Task UploadBatchAsync_And_RetryChecksAsync_Should_CrossCheck_Against_Latest_Pdf_By_UploadedAt()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        var storage = new InMemoryFileStorage();

        storage.SeedObject("pdf/old-tampered.pdf", OldTamperedPdfBytes);
        storage.SeedObject("pdf/latest-valid.pdf", LatestValidPdfBytes);

        var existingInvoice = CreateExistingInvoice(companyId, InvoiceDirection.OUTPUT, hasXml: false);
        var olderPdf = new InvoiceFile
        {
            Id = Guid.NewGuid(),
            InvoiceId = existingInvoice.Id,
            Invoice = existingInvoice,
            FileType = InvoiceFileType.PDF,
            OriginalFilename = "old-tampered.pdf",
            ObjectKey = "pdf/old-tampered.pdf",
            Sha256Hash = "hash-old-pdf",
            FileSizeBytes = OldTamperedPdfBytes.Length,
            UploadedBy = userId,
            UploadedAt = DateTimeOffset.UtcNow.AddMinutes(-30)
        };
        var newerPdf = new InvoiceFile
        {
            Id = Guid.NewGuid(),
            InvoiceId = existingInvoice.Id,
            Invoice = existingInvoice,
            FileType = InvoiceFileType.PDF,
            OriginalFilename = "latest-valid.pdf",
            ObjectKey = "pdf/latest-valid.pdf",
            Sha256Hash = "hash-latest-pdf",
            FileSizeBytes = LatestValidPdfBytes.Length,
            UploadedBy = userId,
            UploadedAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        };
        existingInvoice.Files.Add(olderPdf);
        existingInvoice.Files.Add(newerPdf);
        db.InvoicesList.Add(existingInvoice);
        db.InvoiceFilesList.AddRange(existingInvoice.Files);

        var pdfParser = new StubPdfParser();
        var crossChecker = new StubPdfXmlCrossChecker();
        var uploadService = CreateUploadService(db, storage, companyId, userId, pdfParser, crossChecker);

        var uploadResp = await uploadService.UploadBatchAsync(
            new[] { new UploadFileInput("2C26MGL_00090913.xml", SampleXmlBytes) },
            InvoiceDirection.OUTPUT);

        uploadResp.Processed.Should().ContainSingle();
        uploadResp.Processed[0].AuditStatus.Should().Be(AuditStatus.VERIFIED.ToString());
        existingInvoice.AuditChecks.Should().Contain(c =>
            c.CheckCode == AuditCheckCode.PDF_CROSSCHECK && c.Status == AuditCheckStatus.PASS);

        var invoiceService = new InvoiceService(
            db,
            new FakeCurrentUser(companyId, userId),
            new StubFileSecurityGuard(),
            storage,
            new StubXmlAuditEngine(BuildParsedInvoice()),
            new StubXmlInvoiceParser(BuildParsedInvoice()),
            pdfParser,
            crossChecker,
            new DataMaskingService(),
            new NoOpAuditLogService(),
            null!,
            null!,
            null!);

        var retried = await invoiceService.RetryChecksAsync(existingInvoice.Id);
        retried.AuditStatus.Should().Be(AuditStatus.VERIFIED.ToString());
        retried.AuditChecks.Should().Contain(c =>
            c.CheckCode == AuditCheckCode.PDF_CROSSCHECK.ToString() && c.Status == AuditCheckStatus.PASS.ToString());
    }

    [Fact]
    public async Task UploadBatchAsync_Should_Delete_Orphaned_Minio_Object_When_SaveChangesAsync_Fails()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        db.ThrowOnSaveChanges = new DbUpdateException("Simulated unique constraint race condition");
        var storage = new InMemoryFileStorage();

        var service = CreateUploadService(db, storage, companyId, userId);

        var act = () => service.UploadBatchAsync(
            new[] { new UploadFileInput("2C26MGL_00090913.xml", SampleXmlBytes) },
            InvoiceDirection.OUTPUT);

        await act.Should().ThrowAsync<DbUpdateException>();
        storage.DeletedObjectKeys.Should().ContainSingle();
        storage.Objects.Should().BeEmpty();
    }

    [Fact]
    public async Task UploadBatchAsync_Should_Report_A_Save_Failure_Per_File_In_A_Batch()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        db.ThrowOnSaveChanges = new DbUpdateException("Simulated numeric overflow");
        var storage = new InMemoryFileStorage();
        var service = CreateUploadService(db, storage, companyId, userId);

        var response = await service.UploadBatchAsync(
            new[]
            {
                new UploadFileInput("first.xml", SampleXmlBytes),
                new UploadFileInput("second.xml", SampleXmlBytes.Concat("\n"u8.ToArray()).ToArray())
            },
            InvoiceDirection.OUTPUT);

        response.Processed.Should().BeEmpty();
        response.Rejected.Select(r => r.Filename).Should().Equal("first.xml", "second.xml");
        response.Rejected[0].ErrorCode.Should().Be("FILE_PROCESSING_FAILED");
        response.Rejected[0].Reason.Should().NotContain("Simulated");
        storage.Objects.Should().BeEmpty();
    }

    [Fact]
    public async Task UploadBatchAsync_Should_Not_Delete_Archived_Minio_Object_Of_SoftDeleted_Invoice_On_SaveFailure()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        var storage = new InMemoryFileStorage();

        var existingSha256 = Convert.ToHexString(SHA256.HashData(SampleXmlBytes)).ToLowerInvariant();
        var softDeletedInvoice = CreateExistingInvoice(companyId, InvoiceDirection.INPUT, hasXml: true);
        softDeletedInvoice.Deleted = true;
        var archivedFile = new InvoiceFile
        {
            Id = Guid.NewGuid(),
            InvoiceId = softDeletedInvoice.Id,
            Invoice = softDeletedInvoice,
            FileType = InvoiceFileType.XML,
            OriginalFilename = "archived.xml",
            ObjectKey = $"{companyId:D}/2026/11/{existingSha256}.xml",
            Sha256Hash = existingSha256,
            FileSizeBytes = SampleXmlBytes.Length,
            UploadedBy = userId,
            UploadedAt = DateTimeOffset.UtcNow.AddDays(-1)
        };
        softDeletedInvoice.Files.Add(archivedFile);
        db.InvoicesList.Add(softDeletedInvoice);
        db.InvoiceFilesList.Add(archivedFile);
        storage.SeedObject(archivedFile.ObjectKey, SampleXmlBytes);

        db.ThrowOnSaveChanges = new DbUpdateException("Simulated persistence failure");
        var service = CreateUploadService(db, storage, companyId, userId);

        var act = () => service.UploadBatchAsync(
            new[] { new UploadFileInput("2C26MGL_00090913.xml", SampleXmlBytes) },
            InvoiceDirection.OUTPUT);

        await act.Should().ThrowAsync<DbUpdateException>();
        storage.DeletedObjectKeys.Should().BeEmpty();
        storage.Objects.Should().ContainKey(archivedFile.ObjectKey);
    }

    [Fact]
    public async Task UploadBatchAsync_Xml_From_Another_Seller_With_Same_DlhdonId_Should_Create_New_Invoice_Not_Direction_Mismatch()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        var storage = new InMemoryFileStorage();
        var existingInvoice = CreateExistingInvoice(companyId, InvoiceDirection.INPUT, hasXml: true);
        AddXmlFile(db, existingInvoice, userId);

        var otherSellerInvoice = BuildParsedInvoice() with
        {
            Seller = new ParsedParty("0109999999", "CÔNG TY NHÀ CUNG CẤP KHÁC", null, null),
            TemplateCode = "1",
            SerialCode = "C26TQA",
            InvoiceNumber = "07361300"
        };
        var service = CreateUploadService(db, storage, companyId, userId, xmlInvoice: otherSellerInvoice);

        var response = await service.UploadBatchAsync(
            new[] { new UploadFileInput("1C26TQA_07361300.xml", SampleXmlBytes) },
            InvoiceDirection.OUTPUT);

        response.Rejected.Should().BeEmpty();
        response.Processed.Should().ContainSingle();
        response.Processed[0].InvoiceId.Should().NotBe(existingInvoice.Id);
        db.InvoicesList.Should().HaveCount(2);
        var created = db.InvoicesList.Single(i => i.Id == response.Processed[0].InvoiceId);
        created.SellerTaxCode.Should().Be("0109999999");
        created.LookupCode.Should().Be("LK-100");
        created.Direction.Should().Be(InvoiceDirection.OUTPUT);
        existingInvoice.Direction.Should().Be(InvoiceDirection.INPUT);
    }

    [Fact]
    public async Task UploadBatchAsync_Xml_From_Same_Seller_With_Same_DlhdonId_But_Another_Number_Should_Not_Be_Duplicate()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        var storage = new InMemoryFileStorage();
        var existingInvoice = CreateExistingInvoice(companyId, InvoiceDirection.INPUT, hasXml: true);
        AddXmlFile(db, existingInvoice, userId);

        var nextInvoice = BuildParsedInvoice() with { InvoiceNumber = "00090914" };
        var service = CreateUploadService(db, storage, companyId, userId, xmlInvoice: nextInvoice);

        var response = await service.UploadBatchAsync(
            new[] { new UploadFileInput("2C26MGL_00090914.xml", SampleXmlBytes) },
            InvoiceDirection.INPUT);

        response.Rejected.Should().BeEmpty();
        response.Processed.Should().ContainSingle();
        response.Processed[0].InvoiceId.Should().NotBe(existingInvoice.Id);
        db.InvoicesList.Select(i => i.InvoiceNumber).Should().BeEquivalentTo(new[] { "00090913", "00090914" });
    }

    [Fact]
    public async Task UploadBatchAsync_Same_Invoice_Again_Should_Report_Duplicate_With_Existing_Key()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        var storage = new InMemoryFileStorage();
        var existingInvoice = CreateExistingInvoice(companyId, InvoiceDirection.INPUT, hasXml: true);
        existingInvoice.InvoiceNumber = "90913";
        AddXmlFile(db, existingInvoice, userId);
        var service = CreateUploadService(db, storage, companyId, userId);

        var act = () => service.UploadBatchAsync(
            new[] { new UploadFileInput("2C26MGL_00090913.xml", SampleXmlBytes) },
            InvoiceDirection.INPUT);

        var ex = (await act.Should().ThrowAsync<DuplicateInvoiceException>()).Which;
        ex.InvoiceKey.Should().Be(existingInvoice.GetInvoiceKey());
        ex.Message.Should().Contain("099000000243|2|C26MGL|90913");
        db.InvoicesList.Should().ContainSingle();
        storage.Objects.Should().BeEmpty();
    }

    [Fact]
    public async Task UploadBatchAsync_Pdf_With_Only_LookupCode_Should_Still_Pair_With_Xml_Invoice()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        var storage = new InMemoryFileStorage();
        var existingInvoice = CreateExistingInvoice(companyId, InvoiceDirection.INPUT, hasXml: true);
        AddXmlFile(db, existingInvoice, userId);
        storage.SeedObject(existingInvoice.Files.Single().ObjectKey, SampleXmlBytes);
        var lookupOnlyPdf = new FixedPdfParser(BuildPdfExtraction(sellerTaxCode: null, serialCode: null, invoiceNumber: null));
        var service = CreateUploadService(db, storage, companyId, userId, pdfParser: lookupOnlyPdf);

        var response = await service.UploadBatchAsync(
            new[] { new UploadFileInput("lookup-only.pdf", LatestValidPdfBytes) },
            InvoiceDirection.INPUT);

        response.Rejected.Should().BeEmpty();
        response.Processed.Should().ContainSingle();
        response.Processed[0].InvoiceId.Should().Be(existingInvoice.Id);
        db.InvoicesList.Should().ContainSingle();
    }

    [Fact]
    public async Task UploadBatchAsync_Pdf_From_Another_Seller_With_Same_LookupCode_Should_Not_Pair_Or_Reject()
    {
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var db = CreateSeededDb(companyId);
        var storage = new InMemoryFileStorage();
        var existingInvoice = CreateExistingInvoice(companyId, InvoiceDirection.INPUT, hasXml: true);
        AddXmlFile(db, existingInvoice, userId);
        var otherSellerPdf = new FixedPdfParser(BuildPdfExtraction(sellerTaxCode: "0109999999", serialCode: "C26TQA", invoiceNumber: "07361300"));
        var service = CreateUploadService(db, storage, companyId, userId, pdfParser: otherSellerPdf);

        var response = await service.UploadBatchAsync(
            new[] { new UploadFileInput("other-seller.pdf", LatestValidPdfBytes) },
            InvoiceDirection.OUTPUT);

        response.Rejected.Should().BeEmpty();
        response.Processed.Should().ContainSingle();
        response.Processed[0].InvoiceId.Should().NotBe(existingInvoice.Id);
        existingInvoice.ActiveFiles.Should().ContainSingle(f => f.FileType == InvoiceFileType.XML);
        existingInvoice.ActiveFiles.Should().NotContain(f => f.FileType == InvoiceFileType.PDF);
    }

    private static void AddXmlFile(FakeAppDbContext db, Invoice invoice, Guid userId)
    {
        var xmlFile = new InvoiceFile
        {
            Id = Guid.NewGuid(),
            InvoiceId = invoice.Id,
            Invoice = invoice,
            FileType = InvoiceFileType.XML,
            OriginalFilename = "existing.xml",
            ObjectKey = $"xml/{invoice.Id:N}.xml",
            Sha256Hash = $"xml-hash-{invoice.Id:N}",
            FileSizeBytes = 100,
            UploadedBy = userId,
            UploadedAt = DateTimeOffset.UtcNow.AddMinutes(-10)
        };
        invoice.Files.Add(xmlFile);
        db.InvoicesList.Add(invoice);
        db.InvoiceFilesList.Add(xmlFile);
    }

    private static PdfExtractionResult BuildPdfExtraction(string? sellerTaxCode, string? serialCode, string? invoiceNumber) => new(
        HasExtractableText: true,
        PageCount: 1,
        RawText: "%PDF-1.4",
        SellerTaxCode: sellerTaxCode,
        TemplateCode: null,
        SerialCode: serialCode,
        InvoiceNumber: invoiceNumber,
        IssueDate: new DateOnly(2026, 11, 25),
        TotalAmount: 300000m,
        Mccqt: null,
        LookupCode: "LK-100",
        Notes: Array.Empty<string>());

    private static InvoiceUploadService CreateUploadService(
        FakeAppDbContext db,
        InMemoryFileStorage storage,
        Guid companyId,
        Guid userId,
        IPdfParser? pdfParser = null,
        IPdfXmlCrossChecker? crossChecker = null,
        ParsedInvoice? xmlInvoice = null) =>
        new(
            db,
            new FakeCurrentUser(companyId, userId),
            new StubFileSecurityGuard(),
            storage,
            new StubXmlAuditEngine(xmlInvoice ?? BuildParsedInvoice()),
            new StubXmlInvoiceParser(xmlInvoice ?? BuildParsedInvoice()),
            pdfParser ?? new StubPdfParser(),
            crossChecker ?? new StubPdfXmlCrossChecker(),
            new NoOpAuditLogService(),
            NullLogger<InvoiceUploadService>.Instance);

    private static FakeAppDbContext CreateSeededDb(Guid companyId)
    {
        var db = new FakeAppDbContext();
        db.CompaniesList.Add(new Company
        {
            Id = companyId,
            Name = "HỘ KINH DOANH TEST",
            TaxCode = "099000000243",
            SettingsJson = "{\"roundingTolerance\":1}"
        });
        return db;
    }

    private static Invoice CreateExistingInvoice(Guid companyId, InvoiceDirection direction, bool hasXml) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        Direction = direction,
        TemplateCode = "2",
        SerialCode = "C26MGL",
        InvoiceNumber = "00090913",
        IssueDate = new DateOnly(2026, 11, 25),
        LookupCode = "LK-100",
        SellerTaxCode = "099000000243",
        SellerName = "HỘ KINH DOANH MẪU THỊ GIẢ LẬP",
        TotalAmount = 300000m,
        LifecycleStatus = LifecycleStatus.ORIGINAL,
        AuditStatus = hasXml ? AuditStatus.VERIFIED : AuditStatus.PENDING_XML,
        Deleted = false,
        CreatedDate = DateTimeOffset.UtcNow
    };

    private static ParsedInvoice BuildParsedInvoice() => new(
        Version: "2.1.0",
        InvoiceType: "Hóa đơn bán hàng",
        TemplateCode: "2",
        SerialCode: "C26MGL",
        InvoiceNumber: "00090913",
        IssueDate: new DateOnly(2026, 11, 25),
        CurrencyCode: "VND",
        ExchangeRate: 1m,
        LookupCode: "LK-100",
        Mccqt: "M2-26-99ZZ9-00009000992",
        QrCodeData: null,
        Seller: new ParsedParty("099000000243", "HỘ KINH DOANH MẪU THỊ GIẢ LẬP", null, null),
        Buyer: new ParsedParty("9900000202", "BUYER", null, null),
        Items: new[] { new ParsedInvoiceItem(1, 1, "HH1", "Hoa tươi", "Bó", 1m, 300000m, null, 0m, "0%", 0m, 300000m) },
        Totals: new ParsedTotals(300000m, 0m, 0m, 300000m, null),
        RelatedInvoice: null,
        HasSellerSignature: true,
        HasTaxAuthoritySignature: false,
        IsWrappedInTDiep: false,
        ParseWarnings: Array.Empty<string>());

    private sealed class StubFileSecurityGuard : IFileSecurityGuard
    {
        public DetectedFileKind DetectKind(ReadOnlySpan<byte> headerBytes) => DetectedFileKind.Xml;

        public ValidatedFile ValidateFile(string fileName, byte[] content)
        {
            var kind = fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                ? DetectedFileKind.Pdf
                : DetectedFileKind.Xml;
            return new ValidatedFile(fileName, kind, content);
        }

        public Task<ZipExtractionResult> ExtractZipAsync(Stream zipStream, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ZipExtractionResult> ExtractZipAsync(
            Stream zipStream,
            UploadBatchBudget? batchBudget,
            CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public UploadBatchBudget CreateBatchBudget() => new(500, 200L * 1024 * 1024);

        public UploadLimitsSnapshot DescribeLimits() =>
            new(10L * 1024 * 1024, 50L * 1024 * 1024, 200, 500, 200L * 1024 * 1024);
    }

    private sealed class StubXmlAuditEngine(ParsedInvoice parsed) : IXmlAuditEngine
    {
        public Task<XmlAuditResult> AuditAsync(byte[] xmlContent, XmlAuditContext context, CancellationToken cancellationToken = default)
        {
            var checks = new[]
            {
                AuditCheckResult.Pass(AuditCheckCode.SIGNATURE, "Valid"),
                AuditCheckResult.Pass(AuditCheckCode.SIGNING_TIME, "Valid"),
                AuditCheckResult.Pass(AuditCheckCode.CA_CHAIN, "Valid"),
                AuditCheckResult.Pass(AuditCheckCode.MATH, "Valid"),
                AuditCheckResult.Pass(AuditCheckCode.TAX_CODE, "Valid")
            };
            return Task.FromResult(new XmlAuditResult(
                parsed,
                checks,
                AuditStatus.VERIFIED,
                DateTimeOffset.UtcNow,
                null,
                null,
                Array.Empty<string>()));
        }
    }

    private sealed class StubXmlInvoiceParser(ParsedInvoice parsed) : IXmlInvoiceParser
    {
        public ParsedInvoice Parse(byte[] xmlContent) => parsed;
    }

    private sealed class FixedPdfParser(PdfExtractionResult result) : IPdfParser
    {
        public PdfExtractionResult Extract(byte[] pdfContent) => result;
    }

    private sealed class StubPdfParser : IPdfParser
    {
        public PdfExtractionResult Extract(byte[] pdfContent)
        {
            var text = Encoding.ASCII.GetString(pdfContent);
            var isTampered = text.Contains("OLD_TAMPERED_PDF", StringComparison.Ordinal);
            return new PdfExtractionResult(
                HasExtractableText: true,
                PageCount: 1,
                RawText: text,
                SellerTaxCode: "099000000243",
                TemplateCode: "2",
                SerialCode: "C26MGL",
                InvoiceNumber: "00090913",
                IssueDate: new DateOnly(2026, 11, 25),
                TotalAmount: isTampered ? 999000m : 300000m,
                LookupCode: "LK-100",
                Mccqt: "M2-26-99ZZ9-00009000992",
                Notes: Array.Empty<string>());
        }
    }

    private sealed class StubPdfXmlCrossChecker : IPdfXmlCrossChecker
    {
        public PdfCrossCheckOutcome CrossCheck(PdfExtractionResult pdf, ParsedInvoice xml, decimal roundingTolerance = 1m)
        {
            var xmlTotal = xml.Totals.TotalAmount ?? 0m;
            if (pdf.TotalAmount != xmlTotal)
            {
                return new PdfCrossCheckOutcome(
                    AuditCheckResult.Fail(AuditCheckCode.PDF_CROSSCHECK, "PDF_XML_TAMPER_MISMATCH"),
                    false);
            }

            return new PdfCrossCheckOutcome(
                AuditCheckResult.Pass(AuditCheckCode.PDF_CROSSCHECK, "PDF matches XML"),
                false);
        }

        public AuditStatus DetermineStandaloneStatus(PdfExtractionResult pdf) => AuditStatus.PENDING_XML;
    }

    private sealed class InMemoryFileStorage : IFileStorage
    {
        public Dictionary<string, byte[]> Objects { get; } = new(StringComparer.Ordinal);
        public List<string> DeletedObjectKeys { get; } = new();

        public void SeedObject(string objectKey, byte[] content) => Objects[objectKey] = content;

        public Task EnsureBucketExistsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public async Task<StoredFileResult> UploadAsync(
            Guid companyId,
            string extension,
            string contentType,
            Stream content,
            DateTimeOffset? timestampUtc = null,
            CancellationToken cancellationToken = default)
        {
            using var ms = new MemoryStream();
            await content.CopyToAsync(ms, cancellationToken);
            var bytes = ms.ToArray();
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var key = $"{companyId:D}/2026/11/{hash}.{extension.TrimStart('.').ToLowerInvariant()}";
            Objects[key] = bytes;
            return new StoredFileResult(key, hash, bytes.LongLength);
        }

        public Task<Stream> DownloadAsync(string objectKey, CancellationToken cancellationToken = default)
        {
            if (!Objects.TryGetValue(objectKey, out var bytes))
            {
                throw new NotFoundException($"Object '{objectKey}' not found.", "FILE_NOT_FOUND");
            }

            return Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
        }

        public Task<bool> ExistsAsync(string objectKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(Objects.ContainsKey(objectKey));

        public Task DeleteIfExistsAsync(string objectKey, CancellationToken cancellationToken = default)
        {
            DeletedObjectKeys.Add(objectKey);
            Objects.Remove(objectKey);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCurrentUser : ICurrentUser
    {
        public FakeCurrentUser(Guid companyId, Guid userId)
        {
            CompanyId = companyId;
            UserId = userId;
        }

        public Guid? UserId { get; }
        public Guid? CompanyId { get; }
        public string? Email => "accountant@local.test";
        public UserRole? Role => UserRole.ACCOUNTANT;
        public string? IpAddress => "127.0.0.1";
        public bool IsAuthenticated => true;
    }

    private sealed class NoOpAuditLogService : IAuditLogService
    {
        public Task WriteAsync(
            Guid companyId,
            Guid? userId,
            string action,
            string entityType,
            string? entityId,
            object? payload,
            string? ipAddress,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeAppDbContext : IAppDbContext
    {
        public Exception? ThrowOnSaveChanges { get; set; }
        public List<Company> CompaniesList { get; } = new();
        public List<Invoice> InvoicesList { get; } = new();
        public List<InvoiceItem> InvoiceItemsList { get; } = new();
        public List<InvoiceFile> InvoiceFilesList { get; } = new();
        public List<AuditCheck> AuditChecksList { get; } = new();

        public DbSet<Company> Companies => new InMemoryDbSet<Company>(CompaniesList);
        public DbSet<User> Users => throw new NotImplementedException();
        public DbSet<Invoice> Invoices => new InMemoryDbSet<Invoice>(InvoicesList);
        public DbSet<InvoiceItem> InvoiceItems => new InMemoryDbSet<InvoiceItem>(InvoiceItemsList);
        public DbSet<InvoiceFile> InvoiceFiles => new InMemoryDbSet<InvoiceFile>(InvoiceFilesList);
        public DbSet<AuditCheck> AuditChecks => new InMemoryDbSet<AuditCheck>(AuditChecksList);
        public DbSet<InvoicePaymentConfirmation> InvoicePaymentConfirmations => new InMemoryDbSet<InvoicePaymentConfirmation>(PaymentConfirmationsList);
        public List<InvoicePaymentConfirmation> PaymentConfirmationsList { get; } = new();
        public DbSet<PartnerTaxCache> PartnerTaxCaches => throw new NotImplementedException();
        public DbSet<ReconciliationSession> ReconciliationSessions => throw new NotImplementedException();
        public DbSet<AuditLog> AuditLogs => throw new NotImplementedException();
        public DbSet<RevokedRefreshToken> RevokedRefreshTokens => throw new NotImplementedException();
        public DbSet<EmailSyncConfig> EmailSyncConfigs => throw new NotImplementedException();
        public DbSet<EmailSyncLog> EmailSyncLogs => throw new NotImplementedException();
        public DbSet<EmailSyncMessage> EmailSyncMessages => throw new NotImplementedException();

        public void ClearTracking()
        {
        }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            if (ThrowOnSaveChanges is not null)
            {
                throw ThrowOnSaveChanges;
            }

            return Task.FromResult(1);
        }

        public Task<TResult> ExecuteInTransactionAsync<TResult>(
            Func<CancellationToken, Task<TResult>> operation,
            CancellationToken cancellationToken = default) => operation(cancellationToken);
    }

    private sealed class InMemoryDbSet<T> : DbSet<T>, IQueryable<T>, IAsyncEnumerable<T>
        where T : class
    {
        private readonly List<T> _items;
        private readonly IQueryable<T> _queryable;

        public InMemoryDbSet(List<T> items)
        {
            _items = items;
            _queryable = items.AsQueryable();
        }

        public override IEntityType EntityType => null!;
        public Type ElementType => _queryable.ElementType;
        public Expression Expression => _queryable.Expression;
        public IQueryProvider Provider => new InMemoryAsyncQueryProvider<T>(_queryable.Provider);

        public override EntityEntry<T> Add(T entity)
        {
            _items.Add(entity);
            return null!;
        }

        public override void RemoveRange(IEnumerable<T> entities)
        {
            foreach (var entity in entities.ToList())
            {
                _items.Remove(entity);
            }
        }

        public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();

        public override IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
            new InMemoryAsyncEnumerator<T>(_items.GetEnumerator());
    }

    private sealed class InMemoryAsyncQueryProvider<TEntity> : IAsyncQueryProvider
    {
        private readonly IQueryProvider _inner;

        public InMemoryAsyncQueryProvider(IQueryProvider inner) => _inner = inner;

        public IQueryable CreateQuery(Expression expression) =>
            new InMemoryAsyncEnumerable<TEntity>(StripEfMethods(expression));

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) =>
            new InMemoryAsyncEnumerable<TElement>(StripEfMethods(expression));

        public object? Execute(Expression expression) => _inner.Execute(StripEfMethods(expression));
        public TResult Execute<TResult>(Expression expression) => _inner.Execute<TResult>(StripEfMethods(expression));

        public TResult ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken = default)
        {
            var stripped = StripEfMethods(expression);
            var expectedResultType = typeof(TResult).GetGenericArguments()[0];
            var executeMethod = typeof(IQueryProvider)
                .GetMethod(nameof(IQueryProvider.Execute), 1, new[] { typeof(Expression) })!
                .MakeGenericMethod(expectedResultType);
            var result = executeMethod.Invoke(_inner, new object[] { stripped });
            return (TResult)typeof(Task).GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(expectedResultType)
                .Invoke(null, new[] { result })!;
        }

        private static Expression StripEfMethods(Expression expression) =>
            new EfMethodStrippingVisitor().Visit(expression);
    }

    private sealed class EfMethodStrippingVisitor : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(EntityFrameworkQueryableExtensions) &&
                (node.Method.Name == nameof(EntityFrameworkQueryableExtensions.AsNoTracking) ||
                 node.Method.Name == nameof(EntityFrameworkQueryableExtensions.Include) ||
                 node.Method.Name == nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters)) &&
                node.Arguments.Count >= 1)
            {
                return Visit(node.Arguments[0]);
            }

            return base.VisitMethodCall(node);
        }
    }

    private sealed class InMemoryAsyncEnumerable<T> : EnumerableQuery<T>, IAsyncEnumerable<T>, IQueryable<T>
    {
        public InMemoryAsyncEnumerable(Expression expression) : base(expression) { }

        public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
            new InMemoryAsyncEnumerator<T>(this.AsEnumerable().GetEnumerator());

        IQueryProvider IQueryable.Provider => new InMemoryAsyncQueryProvider<T>(this);
    }

    private sealed class InMemoryAsyncEnumerator<T> : IAsyncEnumerator<T>
    {
        private readonly IEnumerator<T> _inner;
        public InMemoryAsyncEnumerator(IEnumerator<T> inner) => _inner = inner;
        public T Current => _inner.Current;
        public ValueTask<bool> MoveNextAsync() => new(_inner.MoveNext());
        public ValueTask DisposeAsync()
        {
            _inner.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
