using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Upload;

public sealed class InvoiceUploadService : IInvoiceUploadService
{
    public const string DirectionMismatchErrorCode = "DIRECTION_MISMATCH";

    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IFileSecurityGuard _fileSecurityGuard;
    private readonly IFileStorage _fileStorage;
    private readonly IXmlAuditEngine _xmlAuditEngine;
    private readonly IXmlInvoiceParser _xmlInvoiceParser;
    private readonly IPdfParser _pdfParser;
    private readonly IPdfXmlCrossChecker _pdfXmlCrossChecker;
    private readonly IAuditLogService _auditLogService;

    public InvoiceUploadService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        IFileSecurityGuard fileSecurityGuard,
        IFileStorage fileStorage,
        IXmlAuditEngine xmlAuditEngine,
        IXmlInvoiceParser xmlInvoiceParser,
        IPdfParser pdfParser,
        IPdfXmlCrossChecker pdfXmlCrossChecker,
        IAuditLogService auditLogService)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _fileSecurityGuard = fileSecurityGuard;
        _fileStorage = fileStorage;
        _xmlAuditEngine = xmlAuditEngine;
        _xmlInvoiceParser = xmlInvoiceParser;
        _pdfParser = pdfParser;
        _pdfXmlCrossChecker = pdfXmlCrossChecker;
        _auditLogService = auditLogService;
    }

    public async Task<BatchUploadResponse> UploadBatchAsync(
        IReadOnlyList<UploadFileInput> files,
        InvoiceDirection direction,
        CancellationToken cancellationToken = default)
    {
        var (companyId, userId) = RequireAuthenticatedContext();

        if (files is null || files.Count == 0)
        {
            throw new DomainException("NO_FILES_PROVIDED", "At least one file (.xml, .pdf, or .zip) must be uploaded.", 400);
        }

        var company = await _dbContext.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
            ?? throw new NotFoundException("Company profile was not found.", "COMPANY_NOT_FOUND");

        var settings = CompanySettings.Parse(company.SettingsJson);

        var candidateFiles = new List<ValidatedFile>();
        var rejected = new List<RejectedFileItemDto>();

        // 1. Validate magic bytes, size limits, and expand ZIP archives (fail fast on security violations)
        foreach (var input in files)
        {
            try
            {
                var validated = _fileSecurityGuard.ValidateFile(input.FileName, input.Content);
                if (validated.Kind == DetectedFileKind.Zip)
                {
                    await using var zipStream = new MemoryStream(validated.Content, writable: false);
                    var extracted = await _fileSecurityGuard.ExtractZipAsync(zipStream, cancellationToken);
                    candidateFiles.AddRange(extracted.Files);
                    foreach (var rej in extracted.Rejected)
                    {
                        rejected.Add(new RejectedFileItemDto(rej.EntryName, rej.ErrorCode, rej.Reason));
                    }
                }
                else
                {
                    candidateFiles.Add(validated);
                }
            }
            catch (SecurityValidationException secEx)
            {
                await _auditLogService.WriteAsync(
                    companyId,
                    userId,
                    "SECURITY_REJECTED",
                    "Upload",
                    input.FileName,
                    new { filename = input.FileName, errorCode = secEx.ErrorCode, reason = secEx.Message },
                    _currentUser.IpAddress,
                    cancellationToken);
                throw;
            }
        }

        // Process XML files before PDF files so PDFs in the same batch pair immediately with their XMLs
        var orderedCandidates = candidateFiles
            .OrderBy(f => f.Kind == DetectedFileKind.Xml ? 0 : 1)
            .ToList();

        var totalReceived = orderedCandidates.Count + rejected.Count;
        var processed = new List<ProcessedFileItemDto>();
        var skippedDuplicates = new List<SkippedDuplicateItemDto>();
        var seenHashesInBatch = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in orderedCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var sha256 = InvoiceAuditPersistenceHelper.ComputeSha256Hex(file.Content);

            // Idempotency check (in-batch + persisted active invoice files)
            if (seenHashesInBatch.TryGetValue(sha256, out var batchInvoiceId))
            {
                skippedDuplicates.Add(new SkippedDuplicateItemDto(
                    file.FileName,
                    "DUPLICATE_FILE_SKIPPED",
                    batchInvoiceId,
                    sha256));
                continue;
            }

            var existingFiles = await _dbContext.InvoiceFiles
                .AsNoTracking()
                .Where(f => f.Sha256Hash == sha256 &&
                            f.Invoice.CompanyId == companyId)
                .Select(f => new { f.InvoiceId, f.Invoice.IsDeleted })
                .ToListAsync(cancellationToken);

            var existingActiveFile = existingFiles.FirstOrDefault(f => !f.IsDeleted);
            if (existingActiveFile is not null)
            {
                skippedDuplicates.Add(new SkippedDuplicateItemDto(
                    file.FileName,
                    "DUPLICATE_FILE_SKIPPED",
                    existingActiveFile.InvoiceId,
                    sha256));
                continue;
            }

            var isReuploadOfArchivedObject = existingFiles.Count > 0;
            var isSingleFileUpload = orderedCandidates.Count == 1 && rejected.Count == 0;

            if (file.Kind == DetectedFileKind.Xml)
            {
                await ProcessXmlFileAsync(
                    file,
                    sha256,
                    direction,
                    company,
                    settings,
                    userId,
                    isSingleFileUpload,
                    isReuploadOfArchivedObject,
                    processed,
                    rejected,
                    seenHashesInBatch,
                    cancellationToken);
            }
            else if (file.Kind == DetectedFileKind.Pdf)
            {
                await ProcessPdfFileAsync(
                    file,
                    sha256,
                    direction,
                    companyId,
                    settings,
                    userId,
                    isSingleFileUpload,
                    isReuploadOfArchivedObject,
                    processed,
                    rejected,
                    seenHashesInBatch,
                    cancellationToken);
            }
        }

        return new BatchUploadResponse(
            TotalFilesReceived: totalReceived,
            Processed: processed,
            SkippedDuplicates: skippedDuplicates,
            Rejected: rejected);
    }

    private async Task ProcessXmlFileAsync(
        ValidatedFile file,
        string sha256,
        InvoiceDirection direction,
        Company company,
        CompanySettings settings,
        Guid userId,
        bool isSingleFileUpload,
        bool isReuploadOfArchivedObject,
        List<ProcessedFileItemDto> processed,
        List<RejectedFileItemDto> rejected,
        Dictionary<string, Guid> seenHashesInBatch,
        CancellationToken cancellationToken)
    {
        XmlAuditResult auditResult;
        try
        {
            auditResult = await _xmlAuditEngine.AuditAsync(
                file.Content,
                new XmlAuditContext(
                    Direction: direction,
                    CompanyTaxCode: company.TaxCode,
                    CompanyLegacyTaxCode: company.LegacyTaxCode,
                    RoundingTolerance: settings.RoundingTolerance),
                cancellationToken);
        }
        catch (DomainException ex)
        {
            if (isSingleFileUpload)
            {
                throw;
            }

            rejected.Add(new RejectedFileItemDto(file.FileName, ex.ErrorCode, ex.Message));
            return;
        }

        var parsed = auditResult.Invoice;
        var existing = await InvoiceAuditPersistenceHelper.FindMatchingActiveInvoiceAsync(
            _dbContext,
            company.Id,
            parsed.Seller.TaxCode,
            parsed.TemplateCode,
            parsed.SerialCode,
            parsed.InvoiceNumber,
            parsed.LookupCode,
            cancellationToken: cancellationToken);

        if (existing is not null && existing.Direction != direction)
        {
            var mismatchMessage =
                $"Hóa đơn '{parsed.GetInvoiceKey()}' đã tồn tại ở chiều {existing.Direction}, không thể ghép cặp vào chiều {direction}.";
            if (isSingleFileUpload)
            {
                throw new DomainException(DirectionMismatchErrorCode, mismatchMessage, 409);
            }

            rejected.Add(new RejectedFileItemDto(file.FileName, DirectionMismatchErrorCode, mismatchMessage));
            return;
        }

        if (existing is not null && existing.Files.Any(f => f.FileType == InvoiceFileType.XML))
        {
            if (isSingleFileUpload)
            {
                throw new DuplicateInvoiceException(parsed.GetInvoiceKey());
            }

            rejected.Add(new RejectedFileItemDto(
                file.FileName,
                "DUPLICATE_INVOICE",
                $"An active invoice with key '{parsed.GetInvoiceKey()}' already has an XML file."));
            return;
        }

        // Persist immutable raw XML to MinIO
        await using var xmlStream = new MemoryStream(file.Content, writable: false);
        var stored = await _fileStorage.UploadAsync(
            company.Id,
            "xml",
            "application/xml",
            xmlStream,
            DateTimeOffset.UtcNow,
            cancellationToken);

        var warnings = new List<string>(auditResult.Warnings);
        string outcome;
        Invoice targetInvoice;

        try
        {
            if (existing is not null)
            {
                // Pair XML with existing PENDING_XML / MANUAL_REVIEW invoice that already holds a PDF
                targetInvoice = existing;
                InvoiceAuditPersistenceHelper.ApplyParsedXmlToInvoice(targetInvoice, auditResult);

                if (targetInvoice.Items.Count > 0)
                {
                    _dbContext.InvoiceItems.RemoveRange(targetInvoice.Items);
                    targetInvoice.Items.Clear();
                }

                foreach (var item in InvoiceAuditPersistenceHelper.BuildInvoiceItems(targetInvoice.Id, parsed))
                {
                    _dbContext.InvoiceItems.Add(item);
                    if (!targetInvoice.Items.Contains(item))
                    {
                        targetInvoice.Items.Add(item);
                    }
                }

                var newChecks = InvoiceAuditPersistenceHelper.BuildAuditCheckEntities(
                    targetInvoice.Id,
                    auditResult.Checks,
                    auditResult.SellerCertificate);

                // Cross-check against latest existing PDF if present
                var existingPdfFile = targetInvoice.Files
                    .OrderByDescending(f => f.UploadedAt)
                    .FirstOrDefault(f => f.FileType == InvoiceFileType.PDF);
                if (existingPdfFile is not null)
                {
                    var pdfBytes = await DownloadAllBytesAsync(existingPdfFile.ObjectKey, cancellationToken);
                    var pdfExtracted = _pdfParser.Extract(pdfBytes);
                    var crossCheck = _pdfXmlCrossChecker.CrossCheck(pdfExtracted, parsed, settings.RoundingTolerance);
                    newChecks.AddRange(InvoiceAuditPersistenceHelper.BuildAuditCheckEntities(targetInvoice.Id, new[] { crossCheck.Check }));
                    if (crossCheck.Check.Status != AuditCheckStatus.PASS)
                    {
                        warnings.Add(crossCheck.Check.Message);
                    }
                }

                if (targetInvoice.AuditChecks.Count > 0)
                {
                    _dbContext.AuditChecks.RemoveRange(targetInvoice.AuditChecks);
                    targetInvoice.AuditChecks.Clear();
                }

                foreach (var check in newChecks)
                {
                    _dbContext.AuditChecks.Add(check);
                    if (!targetInvoice.AuditChecks.Contains(check))
                    {
                        targetInvoice.AuditChecks.Add(check);
                    }
                }

                var xmlInvoiceFile = new InvoiceFile
                {
                    InvoiceId = targetInvoice.Id,
                    FileType = InvoiceFileType.XML,
                    OriginalFilename = InvoiceAuditPersistenceHelper.Truncate(file.FileName, 255) ?? "invoice.xml",
                    ObjectKey = stored.ObjectKey,
                    Sha256Hash = stored.Sha256Hash,
                    FileSizeBytes = stored.FileSizeBytes,
                    UploadedBy = userId,
                    UploadedAt = DateTimeOffset.UtcNow
                };
                _dbContext.InvoiceFiles.Add(xmlInvoiceFile);
                if (!targetInvoice.Files.Contains(xmlInvoiceFile))
                {
                    targetInvoice.Files.Add(xmlInvoiceFile);
                }

                targetInvoice.AuditStatus = InvoiceAuditPersistenceHelper.ComputeOverallStatus(targetInvoice.AuditChecks, hasXml: true);
                outcome = "CREATED_OR_PAIRED";
            }
            else
            {
                targetInvoice = new Invoice
                {
                    Id = Guid.NewGuid(),
                    CompanyId = company.Id,
                    Direction = direction,
                    LifecycleStatus = LifecycleStatus.ORIGINAL,
                    IsDeleted = false,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                };

                InvoiceAuditPersistenceHelper.ApplyParsedXmlToInvoice(targetInvoice, auditResult, direction);

                foreach (var item in InvoiceAuditPersistenceHelper.BuildInvoiceItems(targetInvoice.Id, parsed))
                {
                    targetInvoice.Items.Add(item);
                }

                foreach (var check in InvoiceAuditPersistenceHelper.BuildAuditCheckEntities(
                             targetInvoice.Id,
                             auditResult.Checks,
                             auditResult.SellerCertificate))
                {
                    targetInvoice.AuditChecks.Add(check);
                }

                targetInvoice.Files.Add(new InvoiceFile
                {
                    InvoiceId = targetInvoice.Id,
                    FileType = InvoiceFileType.XML,
                    OriginalFilename = InvoiceAuditPersistenceHelper.Truncate(file.FileName, 255) ?? "invoice.xml",
                    ObjectKey = stored.ObjectKey,
                    Sha256Hash = stored.Sha256Hash,
                    FileSizeBytes = stored.FileSizeBytes,
                    UploadedBy = userId,
                    UploadedAt = DateTimeOffset.UtcNow
                });

                targetInvoice.AuditStatus = InvoiceAuditPersistenceHelper.ComputeOverallStatus(targetInvoice.AuditChecks, hasXml: true);
                _dbContext.Invoices.Add(targetInvoice);
                outcome = "CREATED_OR_PAIRED";
            }

            await InvoiceAuditPersistenceHelper.ApplyRelatedInvoiceDirectiveAsync(
                _dbContext,
                company.Id,
                targetInvoice.Id,
                auditResult.RelatedInvoiceDirective,
                cancellationToken);

            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            if (!isReuploadOfArchivedObject)
            {
                await SafeRollbackUploadedObjectAsync(stored.ObjectKey);
            }

            throw;
        }

        await _auditLogService.WriteAsync(
            company.Id,
            userId,
            "UPLOAD",
            "Invoice",
            targetInvoice.Id.ToString(),
            new
            {
                filename = file.FileName,
                fileType = "XML",
                outcome,
                auditStatus = targetInvoice.AuditStatus.ToString(),
                sha256
            },
            _currentUser.IpAddress,
            cancellationToken);

        seenHashesInBatch[sha256] = targetInvoice.Id;
        processed.Add(new ProcessedFileItemDto(
            Filename: file.FileName,
            Outcome: outcome,
            InvoiceId: targetInvoice.Id,
            AuditStatus: targetInvoice.AuditStatus.ToString(),
            Warnings: warnings));
    }

    private async Task ProcessPdfFileAsync(
        ValidatedFile file,
        string sha256,
        InvoiceDirection direction,
        Guid companyId,
        CompanySettings settings,
        Guid userId,
        bool isSingleFileUpload,
        bool isReuploadOfArchivedObject,
        List<ProcessedFileItemDto> processed,
        List<RejectedFileItemDto> rejected,
        Dictionary<string, Guid> seenHashesInBatch,
        CancellationToken cancellationToken)
    {
        var pdfExtraction = _pdfParser.Extract(file.Content);

        var existing = await InvoiceAuditPersistenceHelper.FindMatchingActiveInvoiceAsync(
            _dbContext,
            companyId,
            pdfExtraction.SellerTaxCode,
            pdfExtraction.TemplateCode,
            pdfExtraction.SerialCode,
            pdfExtraction.InvoiceNumber,
            pdfExtraction.LookupCode,
            cancellationToken: cancellationToken);

        if (existing is not null && existing.Direction != direction)
        {
            var mismatchMessage =
                $"Hóa đơn '{existing.GetInvoiceKey()}' đã tồn tại ở chiều {existing.Direction}, không thể ghép cặp PDF vào chiều {direction}.";
            if (isSingleFileUpload)
            {
                throw new DomainException(DirectionMismatchErrorCode, mismatchMessage, 409);
            }

            rejected.Add(new RejectedFileItemDto(file.FileName, DirectionMismatchErrorCode, mismatchMessage));
            return;
        }

        // Persist immutable raw PDF to MinIO
        await using var pdfStream = new MemoryStream(file.Content, writable: false);
        var stored = await _fileStorage.UploadAsync(
            companyId,
            "pdf",
            "application/pdf",
            pdfStream,
            DateTimeOffset.UtcNow,
            cancellationToken);

        var warnings = new List<string>(pdfExtraction.Notes);
        string outcome;
        Invoice targetInvoice;

        try
        {
            if (existing is not null)
            {
                targetInvoice = existing;
                var pdfInvoiceFile = new InvoiceFile
                {
                    InvoiceId = targetInvoice.Id,
                    FileType = InvoiceFileType.PDF,
                    OriginalFilename = InvoiceAuditPersistenceHelper.Truncate(file.FileName, 255) ?? "invoice.pdf",
                    ObjectKey = stored.ObjectKey,
                    Sha256Hash = stored.Sha256Hash,
                    FileSizeBytes = stored.FileSizeBytes,
                    UploadedBy = userId,
                    UploadedAt = DateTimeOffset.UtcNow
                };
                _dbContext.InvoiceFiles.Add(pdfInvoiceFile);
                if (!targetInvoice.Files.Contains(pdfInvoiceFile))
                {
                    targetInvoice.Files.Add(pdfInvoiceFile);
                }

                var xmlFile = targetInvoice.Files
                    .OrderByDescending(f => f.UploadedAt)
                    .FirstOrDefault(f => f.FileType == InvoiceFileType.XML);
                if (xmlFile is not null)
                {
                    var xmlBytes = await DownloadAllBytesAsync(xmlFile.ObjectKey, cancellationToken);
                    var parsedXml = _xmlInvoiceParser.Parse(xmlBytes);
                    var crossCheck = _pdfXmlCrossChecker.CrossCheck(pdfExtraction, parsedXml, settings.RoundingTolerance);

                    var existingCrossChecks = targetInvoice.AuditChecks
                        .Where(c => c.CheckCode == AuditCheckCode.PDF_CROSSCHECK)
                        .ToList();
                    if (existingCrossChecks.Count > 0)
                    {
                        _dbContext.AuditChecks.RemoveRange(existingCrossChecks);
                        foreach (var old in existingCrossChecks)
                        {
                            targetInvoice.AuditChecks.Remove(old);
                        }
                    }

                    var newCheck = InvoiceAuditPersistenceHelper.BuildAuditCheckEntities(
                        targetInvoice.Id,
                        new[] { crossCheck.Check }).Single();
                    _dbContext.AuditChecks.Add(newCheck);
                    if (!targetInvoice.AuditChecks.Contains(newCheck))
                    {
                        targetInvoice.AuditChecks.Add(newCheck);
                    }

                    if (crossCheck.Check.Status != AuditCheckStatus.PASS)
                    {
                        warnings.Add(crossCheck.Check.Message);
                    }

                    targetInvoice.AuditStatus = InvoiceAuditPersistenceHelper.ComputeOverallStatus(
                        targetInvoice.AuditChecks,
                        hasXml: true);
                    outcome = "PAIRED_WITH_XML";
                }
                else
                {
                    outcome = "PAIRED_WITH_PDF";
                }

                targetInvoice.UpdatedAt = DateTimeOffset.UtcNow;
            }
            else
            {
                var standaloneStatus = _pdfXmlCrossChecker.DetermineStandaloneStatus(pdfExtraction);
                var isPendingXml = standaloneStatus == AuditStatus.PENDING_XML;

                var sellerTaxCode = isPendingXml
                    ? TaxCodeNormalizer.Normalize(pdfExtraction.SellerTaxCode) ?? InvoiceAuditPersistenceHelper.ManualReviewSellerPlaceholder
                    : InvoiceAuditPersistenceHelper.ManualReviewSellerPlaceholder;
                var templateCode = !string.IsNullOrWhiteSpace(pdfExtraction.TemplateCode)
                    ? pdfExtraction.TemplateCode.Trim().ToUpperInvariant()
                    : "0";
                var serialCode = isPendingXml && !string.IsNullOrWhiteSpace(pdfExtraction.SerialCode)
                    ? pdfExtraction.SerialCode.Trim().ToUpperInvariant()
                    : InvoiceAuditPersistenceHelper.ManualReviewSerialPlaceholder;
                var invoiceNumber = isPendingXml && !string.IsNullOrWhiteSpace(pdfExtraction.InvoiceNumber)
                    ? pdfExtraction.InvoiceNumber.Trim()
                    : $"{InvoiceAuditPersistenceHelper.ManualReviewNumberPrefix}{sha256[..12]}";

                targetInvoice = new Invoice
                {
                    Id = Guid.NewGuid(),
                    CompanyId = companyId,
                    Direction = direction,
                    TemplateCode = InvoiceAuditPersistenceHelper.Truncate(templateCode, 10)!,
                    SerialCode = InvoiceAuditPersistenceHelper.Truncate(serialCode, 20)!,
                    InvoiceNumber = InvoiceAuditPersistenceHelper.Truncate(invoiceNumber, 20)!,
                    IssueDate = pdfExtraction.IssueDate ?? DateOnly.FromDateTime(DateTime.UtcNow),
                    Mccqt = InvoiceAuditPersistenceHelper.Truncate(pdfExtraction.Mccqt, 50),
                    LookupCode = InvoiceAuditPersistenceHelper.Truncate(pdfExtraction.LookupCode, 100),
                    SellerTaxCode = InvoiceAuditPersistenceHelper.Truncate(sellerTaxCode, 14)!,
                    SellerName = isPendingXml
                        ? "Chờ dữ liệu XML gốc"
                        : "Chưa xác định (PDF scan - cần nhập thủ công)",
                    TotalAmount = pdfExtraction.TotalAmount ?? 0m,
                    LifecycleStatus = LifecycleStatus.ORIGINAL,
                    AuditStatus = standaloneStatus,
                    IsDeleted = false,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                };

                targetInvoice.Files.Add(new InvoiceFile
                {
                    InvoiceId = targetInvoice.Id,
                    FileType = InvoiceFileType.PDF,
                    OriginalFilename = InvoiceAuditPersistenceHelper.Truncate(file.FileName, 255) ?? "invoice.pdf",
                    ObjectKey = stored.ObjectKey,
                    Sha256Hash = stored.Sha256Hash,
                    FileSizeBytes = stored.FileSizeBytes,
                    UploadedBy = userId,
                    UploadedAt = DateTimeOffset.UtcNow
                });

                var initialCheck = isPendingXml
                    ? AuditCheckResult.Warning(
                        AuditCheckCode.PDF_CROSSCHECK,
                        "PDF uploaded without XML. Awaiting original XML file for cryptographic verification and cross-check.",
                        AuditDetails.Of(("status", "PENDING_XML")))
                    : AuditCheckResult.Warning(
                        AuditCheckCode.PDF_CROSSCHECK,
                        "PDF appears to be a scanned/image-only file or missing invoice key. Manual key input required.",
                        AuditDetails.Of(("status", "MANUAL_REVIEW")));

                targetInvoice.AuditChecks.Add(
                    InvoiceAuditPersistenceHelper.BuildAuditCheckEntities(targetInvoice.Id, new[] { initialCheck }).Single());

                _dbContext.Invoices.Add(targetInvoice);
                outcome = isPendingXml ? "CREATED_PENDING_XML" : "CREATED_MANUAL_REVIEW";
            }

            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            if (!isReuploadOfArchivedObject)
            {
                await SafeRollbackUploadedObjectAsync(stored.ObjectKey);
            }

            throw;
        }

        await _auditLogService.WriteAsync(
            companyId,
            userId,
            "UPLOAD",
            "Invoice",
            targetInvoice.Id.ToString(),
            new
            {
                filename = file.FileName,
                fileType = "PDF",
                outcome,
                auditStatus = targetInvoice.AuditStatus.ToString(),
                sha256
            },
            _currentUser.IpAddress,
            cancellationToken);

        seenHashesInBatch[sha256] = targetInvoice.Id;
        processed.Add(new ProcessedFileItemDto(
            Filename: file.FileName,
            Outcome: outcome,
            InvoiceId: targetInvoice.Id,
            AuditStatus: targetInvoice.AuditStatus.ToString(),
            Warnings: warnings));
    }

    private async Task SafeRollbackUploadedObjectAsync(string objectKey)
    {
        try
        {
            await _fileStorage.DeleteIfExistsAsync(objectKey, CancellationToken.None);
        }
        catch
        {
            // Swallow rollback cleanup failure so the original persistence exception is preserved.
        }
    }

    private async Task<byte[]> DownloadAllBytesAsync(string objectKey, CancellationToken cancellationToken)
    {
        await using var stream = await _fileStorage.DownloadAsync(objectKey, cancellationToken);
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, cancellationToken);
        return ms.ToArray();
    }

    private (Guid CompanyId, Guid UserId) RequireAuthenticatedContext()
    {
        if (!_currentUser.IsAuthenticated || !_currentUser.CompanyId.HasValue || !_currentUser.UserId.HasValue)
        {
            throw new UnauthorizedDomainException("Authenticated user context is required.");
        }

        return (_currentUser.CompanyId.Value, _currentUser.UserId.Value);
    }
}
