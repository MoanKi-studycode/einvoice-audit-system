using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EInvoiceAudit.Application.Features.Upload;

public sealed class InvoiceUploadService : IInvoiceUploadService
{
    public const string DirectionMismatchErrorCode = "DIRECTION_MISMATCH";
    public const string FileProcessingFailedErrorCode = "FILE_PROCESSING_FAILED";
    public const string UnreadablePdfErrorCode = "PDF_UNREADABLE";
    public const string PdfFilenameContentMismatchCode = "PDF_FILENAME_CONTENT_MISMATCH";

    private static readonly HashSet<string> SingleFileRejectionCodes = new(StringComparer.Ordinal)
    {
        "EMPTY_FILE",
        "FILE_TOO_LARGE",
        "INVALID_MAGIC_BYTES",
        "INVALID_ZIP_ARCHIVE",
        "ZIP_PASSWORD_PROTECTED"
    };

    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IFileSecurityGuard _fileSecurityGuard;
    private readonly IFileStorage _fileStorage;
    private readonly IXmlAuditEngine _xmlAuditEngine;
    private readonly IXmlInvoiceParser _xmlInvoiceParser;
    private readonly IPdfParser _pdfParser;
    private readonly IPdfXmlCrossChecker _pdfXmlCrossChecker;
    private readonly IAuditLogService _auditLogService;
    private readonly ILogger<InvoiceUploadService> _logger;

    public InvoiceUploadService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        IFileSecurityGuard fileSecurityGuard,
        IFileStorage fileStorage,
        IXmlAuditEngine xmlAuditEngine,
        IXmlInvoiceParser xmlInvoiceParser,
        IPdfParser pdfParser,
        IPdfXmlCrossChecker pdfXmlCrossChecker,
        IAuditLogService auditLogService,
        ILogger<InvoiceUploadService> logger)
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
        _logger = logger;
    }

    public UploadLimitsDto GetUploadLimits()
    {
        var limits = _fileSecurityGuard.DescribeLimits();
        return new UploadLimitsDto(
            MaxFileMegabytes: ToMegabytes(limits.MaxFileBytes),
            MaxZipUncompressedMegabytes: ToMegabytes(limits.MaxZipUncompressedBytes),
            MaxZipEntries: limits.MaxZipEntries,
            MaxBatchFiles: limits.MaxBatchFiles,
            MaxBatchUncompressedMegabytes: ToMegabytes(limits.MaxBatchUncompressedBytes),
            MaxRequestMegabytes: UploadRequestLimits.MaxRequestMegabytes);
    }

    private static long ToMegabytes(long bytes) => bytes / (1024L * 1024L);

    public async Task EnsureBatchFileCountAsync(int fileCount, CancellationToken cancellationToken = default)
    {
        var (companyId, userId) = RequireAuthenticatedContext();
        await EnsureBatchFileCountAsync(_fileSecurityGuard.CreateBatchBudget(), fileCount, companyId, userId, cancellationToken);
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

        var batchBudget = _fileSecurityGuard.CreateBatchBudget();
        await EnsureBatchFileCountAsync(batchBudget, files.Count, companyId, userId, cancellationToken);

        var candidateFiles = new List<ValidatedFile>();
        var rejected = new List<RejectedFileItemDto>();

        foreach (var input in files)
        {
            try
            {
                var validated = _fileSecurityGuard.ValidateFile(input.FileName, input.Content);
                if (validated.Kind == DetectedFileKind.Zip)
                {
                    await using var zipStream = new MemoryStream(validated.Content, writable: false);
                    var extracted = await _fileSecurityGuard.ExtractZipAsync(zipStream, batchBudget, cancellationToken);
                    candidateFiles.AddRange(extracted.Files);
                    foreach (var rej in extracted.Rejected)
                    {
                        rejected.Add(new RejectedFileItemDto(rej.EntryName, rej.ErrorCode, rej.Reason));
                    }
                }
                else
                {
                    batchBudget.ReserveFiles(1);
                    batchBudget.ReserveBytes(validated.Content.LongLength);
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
                if (files.Count == 1 || !SingleFileRejectionCodes.Contains(secEx.ErrorCode))
                {
                    throw;
                }

                rejected.Add(new RejectedFileItemDto(input.FileName, secEx.ErrorCode, secEx.Message));
            }
        }

        var orderedCandidates = candidateFiles
            .OrderBy(f => f.Kind == DetectedFileKind.Xml ? 0 : 1)
            .ToList();

        var totalReceived = orderedCandidates.Count + rejected.Count;
        var processed = new List<ProcessedFileItemDto>();
        var skippedDuplicates = new List<SkippedDuplicateItemDto>();
        var seenHashesInBatch = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var batchXmlFiles = new List<BatchXmlFile>();

        foreach (var file in orderedCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _dbContext.ClearTracking();

            var sha256 = InvoiceAuditPersistenceHelper.ComputeSha256Hex(file.Content);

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
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(f => !f.Deleted &&
                            f.Sha256Hash == sha256 &&
                            f.Invoice.CompanyId == companyId)
                .Select(f => new { f.InvoiceId, InvoiceDeleted = f.Invoice.Deleted })
                .ToListAsync(cancellationToken);

            var existingActiveFile = existingFiles.FirstOrDefault(f => !f.InvoiceDeleted);
            if (existingActiveFile is not null)
            {
                skippedDuplicates.Add(new SkippedDuplicateItemDto(
                    file.FileName,
                    "DUPLICATE_FILE_SKIPPED",
                    existingActiveFile.InvoiceId,
                    sha256));
                if (file.Kind == DetectedFileKind.Xml)
                {
                    batchXmlFiles.Add(new BatchXmlFile(file.FileName, existingActiveFile.InvoiceId));
                }

                continue;
            }

            var isReuploadOfArchivedObject = existingFiles.Count > 0;
            var isSingleFileUpload = orderedCandidates.Count == 1 && rejected.Count == 0;

            try
            {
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

                    if (seenHashesInBatch.TryGetValue(sha256, out var xmlInvoiceId))
                    {
                        batchXmlFiles.Add(new BatchXmlFile(file.FileName, xmlInvoiceId));
                    }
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
                        FindXmlWithSameName(batchXmlFiles, file.FileName),
                        processed,
                        rejected,
                        seenHashesInBatch,
                        cancellationToken);
                }
            }
            catch (Exception ex) when (!isSingleFileUpload && ex is not OperationCanceledException)
            {
                rejected.Add(DescribeProcessingFailure(file.FileName, ex));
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
            cancellationToken: cancellationToken)
            ?? await InvoiceAuditPersistenceHelper.FindInvoiceIdentifiedByLookupCodeAsync(
                _dbContext,
                company.Id,
                parsed.LookupCode,
                hasXml: false,
                cancellationToken);

        if (existing is not null && existing.Direction != direction)
        {
            var mismatchMessage =
                $"Hóa đơn '{existing.GetInvoiceKey()}' đã tồn tại ở chiều {existing.Direction}, không thể ghép cặp vào chiều {direction}.";
            if (isSingleFileUpload)
            {
                throw new DomainException(DirectionMismatchErrorCode, mismatchMessage, 409);
            }

            rejected.Add(new RejectedFileItemDto(file.FileName, DirectionMismatchErrorCode, mismatchMessage));
            return;
        }

        if (existing is not null && existing.ActiveFiles.Any(f => f.FileType == InvoiceFileType.XML))
        {
            if (isSingleFileUpload)
            {
                throw new DuplicateInvoiceException(existing.GetInvoiceKey());
            }

            rejected.Add(new RejectedFileItemDto(
                file.FileName,
                "DUPLICATE_INVOICE",
                $"An active invoice with key '{existing.GetInvoiceKey()}' already has an XML file."));
            return;
        }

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
            List<AuditCheck>? supersedingChecks = null;
            List<InvoiceItem>? replacementItems = null;

            if (existing is not null)
            {
                targetInvoice = existing;
                supersedingChecks = InvoiceAuditPersistenceHelper.BuildAuditCheckEntities(
                    targetInvoice.Id,
                    auditResult.Checks,
                    auditResult.SellerCertificate);

                var existingPdfFile = targetInvoice.ActiveFiles
                    .OrderByDescending(f => f.UploadedAt)
                    .FirstOrDefault(f => f.FileType == InvoiceFileType.PDF);
                if (existingPdfFile is not null)
                {
                    var pdfBytes = await DownloadAllBytesAsync(existingPdfFile.ObjectKey, cancellationToken);
                    var pdfExtracted = _pdfParser.Extract(pdfBytes);
                    var crossCheck = _pdfXmlCrossChecker.CrossCheck(pdfExtracted, parsed, settings.RoundingTolerance);
                    supersedingChecks.AddRange(InvoiceAuditPersistenceHelper.BuildAuditCheckEntities(targetInvoice.Id, new[] { crossCheck.Check }));
                    if (crossCheck.Check.Status != AuditCheckStatus.PASS)
                    {
                        warnings.Add(crossCheck.Check.Message);
                    }
                }

                replacementItems = InvoiceAuditPersistenceHelper.BuildInvoiceItems(targetInvoice.Id, parsed);
            }
            else
            {
                targetInvoice = new Invoice
                {
                    Id = Guid.NewGuid(),
                    CompanyId = company.Id,
                    Direction = direction,
                    LifecycleStatus = LifecycleStatus.ORIGINAL
                };
            }

            outcome = "CREATED_OR_PAIRED";

            await _dbContext.ExecuteInTransactionAsync(async ct =>
            {
                if (existing is not null)
                {
                    InvoiceAuditPersistenceHelper.ApplyParsedXmlToInvoice(targetInvoice, auditResult);
                    await InvoiceAuditPersistenceHelper.SupersedeAuditRecordsAsync(
                        _dbContext,
                        targetInvoice,
                        supersedingChecks!,
                        supersededChecks: _ => true,
                        replacementItems,
                        ct);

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
                }
                else
                {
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

                    _dbContext.Invoices.Add(targetInvoice);
                }

                targetInvoice.AuditStatus = InvoiceAuditPersistenceHelper.ComputeOverallStatus(targetInvoice.ActiveAuditChecks, hasXml: true);

                await _dbContext.SaveChangesAsync(ct);
                await InvoiceLifecycleSynchronizer.SynchronizeAsync(_dbContext, targetInvoice, ct);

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
                    ct);

                return targetInvoice.AuditStatus;
            }, cancellationToken);
        }
        catch
        {
            if (!isReuploadOfArchivedObject)
            {
                await SafeRollbackUploadedObjectAsync(stored.ObjectKey);
            }

            throw;
        }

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
        BatchXmlFile? xmlWithSameName,
        List<ProcessedFileItemDto> processed,
        List<RejectedFileItemDto> rejected,
        Dictionary<string, Guid> seenHashesInBatch,
        CancellationToken cancellationToken)
    {
        var pdfExtraction = _pdfParser.Extract(file.Content);
        if (pdfExtraction.IsUnreadable)
        {
            const string unreadableMessage = "The PDF is corrupted or is not a real PDF document, so it cannot be opened.";
            if (isSingleFileUpload)
            {
                throw new DomainException(UnreadablePdfErrorCode, unreadableMessage, 400);
            }

            rejected.Add(new RejectedFileItemDto(file.FileName, UnreadablePdfErrorCode, unreadableMessage));
            return;
        }

        var existing = await InvoiceAuditPersistenceHelper.FindInvoiceIdentifiedByLookupCodeAsync(
                _dbContext,
                companyId,
                pdfExtraction.LookupCode,
                hasXml: true,
                cancellationToken)
            ?? await InvoiceAuditPersistenceHelper.FindMatchingActiveInvoiceAsync(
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
            AuditCheck? supersedingCrossCheck = null;
            var isNewInvoice = existing is null;

            if (existing is not null)
            {
                targetInvoice = existing;
                var pairedXmlFile = existing.ActiveFiles
                    .OrderByDescending(f => f.UploadedAt)
                    .FirstOrDefault(f => f.FileType == InvoiceFileType.XML);
                if (pairedXmlFile is not null)
                {
                    var xmlBytes = await DownloadAllBytesAsync(pairedXmlFile.ObjectKey, cancellationToken);
                    var parsedXml = _xmlInvoiceParser.Parse(xmlBytes);
                    var crossCheck = _pdfXmlCrossChecker.CrossCheck(pdfExtraction, parsedXml, settings.RoundingTolerance);
                    supersedingCrossCheck = InvoiceAuditPersistenceHelper.BuildAuditCheckEntities(
                        existing.Id,
                        new[] { crossCheck.Check }).Single();
                    if (crossCheck.Check.Status != AuditCheckStatus.PASS)
                    {
                        warnings.Add(crossCheck.Check.Message);
                    }
                }

                outcome = supersedingCrossCheck is null ? "PAIRED_WITH_PDF" : "PAIRED_WITH_XML";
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
                    AuditStatus = standaloneStatus
                };
                targetInvoice.RecalculateVndTotals();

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

                outcome = isPendingXml ? "CREATED_PENDING_XML" : "CREATED_MANUAL_REVIEW";
            }

            await _dbContext.ExecuteInTransactionAsync(async ct =>
            {
                if (isNewInvoice)
                {
                    _dbContext.Invoices.Add(targetInvoice);
                }
                else
                {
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

                    if (supersedingCrossCheck is not null)
                    {
                        await InvoiceAuditPersistenceHelper.SupersedeAuditRecordsAsync(
                            _dbContext,
                            targetInvoice,
                            new[] { supersedingCrossCheck },
                            supersededChecks: check => check.CheckCode == AuditCheckCode.PDF_CROSSCHECK,
                            replacementItems: null,
                            ct);

                        targetInvoice.AuditStatus = InvoiceAuditPersistenceHelper.ComputeOverallStatus(
                            targetInvoice.ActiveAuditChecks,
                            hasXml: true);
                    }
                }

                await _dbContext.SaveChangesAsync(ct);
                await InvoiceLifecycleSynchronizer.SynchronizeAsync(_dbContext, targetInvoice, ct);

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
                    ct);

                return targetInvoice.AuditStatus;
            }, cancellationToken);
        }
        catch
        {
            if (!isReuploadOfArchivedObject)
            {
                await SafeRollbackUploadedObjectAsync(stored.ObjectKey);
            }

            throw;
        }

        if (xmlWithSameName is not null && xmlWithSameName.InvoiceId != targetInvoice.Id)
        {
            warnings.Add($"{PdfFilenameContentMismatchCode}: {xmlWithSameName.FileName}");
        }

        seenHashesInBatch[sha256] = targetInvoice.Id;
        processed.Add(new ProcessedFileItemDto(
            Filename: file.FileName,
            Outcome: outcome,
            InvoiceId: targetInvoice.Id,
            AuditStatus: targetInvoice.AuditStatus.ToString(),
            Warnings: warnings));
    }

    private RejectedFileItemDto DescribeProcessingFailure(string fileName, Exception exception)
    {
        if (exception is DomainException domainException)
        {
            return new RejectedFileItemDto(fileName, domainException.ErrorCode, domainException.Message);
        }

        _logger.LogError(exception, "Failed to process '{FileName}' in an upload batch; the remaining files continue.", fileName);
        return new RejectedFileItemDto(
            fileName,
            FileProcessingFailedErrorCode,
            "The file could not be processed or saved. Other files in the batch were not affected.");
    }

    private static BatchXmlFile? FindXmlWithSameName(IEnumerable<BatchXmlFile> xmlFiles, string pdfFileName)
    {
        var stem = Path.GetFileNameWithoutExtension(pdfFileName);
        var matches = xmlFiles
            .Where(xml => string.Equals(Path.GetFileNameWithoutExtension(xml.FileName), stem, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private async Task SafeRollbackUploadedObjectAsync(string objectKey)
    {
        try
        {
            await _fileStorage.DeleteIfExistsAsync(objectKey, CancellationToken.None);
        }
        catch
        {
        }
    }

    private async Task<byte[]> DownloadAllBytesAsync(string objectKey, CancellationToken cancellationToken)
    {
        await using var stream = await _fileStorage.DownloadAsync(objectKey, cancellationToken);
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, cancellationToken);
        return ms.ToArray();
    }

    private async Task EnsureBatchFileCountAsync(
        UploadBatchBudget batchBudget,
        int fileCount,
        Guid companyId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        try
        {
            batchBudget.EnsureFileCountWithinLimit(fileCount);
        }
        catch (SecurityValidationException secEx)
        {
            await _auditLogService.WriteAsync(
                companyId,
                userId,
                "SECURITY_REJECTED",
                "Upload",
                "batch",
                new { fileCount, limit = batchBudget.MaxFiles, errorCode = secEx.ErrorCode, reason = secEx.Message },
                _currentUser.IpAddress,
                cancellationToken);
            throw;
        }
    }

    private (Guid CompanyId, Guid UserId) RequireAuthenticatedContext()
    {
        if (!_currentUser.IsAuthenticated || !_currentUser.CompanyId.HasValue || !_currentUser.UserId.HasValue)
        {
            throw new UnauthorizedDomainException("Authenticated user context is required.");
        }

        return (_currentUser.CompanyId.Value, _currentUser.UserId.Value);
    }

    private sealed record BatchXmlFile(string FileName, Guid InvoiceId);
}
