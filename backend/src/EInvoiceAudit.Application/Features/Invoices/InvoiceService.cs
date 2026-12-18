using System.IO.Compression;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.Common.Validation;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Domain.ValueObjects;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Invoices;

public sealed class InvoiceService : IInvoiceService
{
    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IFileSecurityGuard _fileSecurityGuard;
    private readonly IFileStorage _fileStorage;
    private readonly IXmlAuditEngine _xmlAuditEngine;
    private readonly IXmlInvoiceParser _xmlInvoiceParser;
    private readonly IPdfParser _pdfParser;
    private readonly IPdfXmlCrossChecker _pdfXmlCrossChecker;
    private readonly IDataMaskingService _dataMaskingService;
    private readonly IAuditLogService _auditLogService;
    private readonly IValidator<ManualKeyRequest> _manualKeyValidator;
    private readonly IValidator<SoftDeleteInvoiceRequest> _softDeleteValidator;
    private readonly IValidator<ExportZipRequest> _exportZipValidator;

    public InvoiceService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        IFileSecurityGuard fileSecurityGuard,
        IFileStorage fileStorage,
        IXmlAuditEngine xmlAuditEngine,
        IXmlInvoiceParser xmlInvoiceParser,
        IPdfParser pdfParser,
        IPdfXmlCrossChecker pdfXmlCrossChecker,
        IDataMaskingService dataMaskingService,
        IAuditLogService auditLogService,
        IValidator<ManualKeyRequest> manualKeyValidator,
        IValidator<SoftDeleteInvoiceRequest> softDeleteValidator,
        IValidator<ExportZipRequest> exportZipValidator)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _fileSecurityGuard = fileSecurityGuard;
        _fileStorage = fileStorage;
        _xmlAuditEngine = xmlAuditEngine;
        _xmlInvoiceParser = xmlInvoiceParser;
        _pdfParser = pdfParser;
        _pdfXmlCrossChecker = pdfXmlCrossChecker;
        _dataMaskingService = dataMaskingService;
        _auditLogService = auditLogService;
        _manualKeyValidator = manualKeyValidator;
        _softDeleteValidator = softDeleteValidator;
        _exportZipValidator = exportZipValidator;
    }

    public async Task<InvoiceListResponse> ListAsync(InvoiceListQuery query, CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();
        if (query.IncludeDeleted && _currentUser.Role != UserRole.ADMIN)
        {
            throw new DomainException(
                "FORBIDDEN",
                "Only administrators can view soft-deleted invoices.",
                403);
        }

        var (_, settings) = await GetCompanyAndSettingsAsync(companyId, cancellationToken);
        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var invoices = query.IncludeDeleted
            ? _dbContext.Invoices.IgnoreQueryFilters()
            : _dbContext.Invoices;

        var baseQuery = invoices
            .AsNoTracking()
            .Where(i => i.CompanyId == companyId && (query.IncludeDeleted || !i.Deleted));

        if (query.Direction.HasValue)
        {
            baseQuery = baseQuery.Where(i => i.Direction == query.Direction.Value);
        }

        if (query.Status.HasValue)
        {
            baseQuery = baseQuery.Where(i => i.AuditStatus == query.Status.Value);
        }

        if (query.FromDate.HasValue)
        {
            baseQuery = baseQuery.Where(i => i.IssueDate >= query.FromDate.Value);
        }

        if (query.ToDate.HasValue)
        {
            baseQuery = baseQuery.Where(i => i.IssueDate <= query.ToDate.Value);
        }

        baseQuery = baseQuery.WhereMatchesSearch(query.Search);

        var totalCount = await baseQuery.CountAsync(cancellationToken);
        var summableQuery = baseQuery
            .Where(i => !i.Deleted &&
                        i.LifecycleStatus != LifecycleStatus.REPLACED &&
                        i.LifecycleStatus != LifecycleStatus.CANCELLED);
        var totalAmountSum = totalCount == 0
            ? 0m
            : await summableQuery.SumAsync(i => i.TotalAmountVnd, cancellationToken) ?? 0m;
        var unconvertedInvoiceCount = totalCount == 0
            ? 0
            : await summableQuery.CountAsync(i => i.TotalAmountVnd == null, cancellationToken);

        var orderedQuery = query.IncludeDeleted
            ? baseQuery
                .OrderByDescending(i => i.Deleted)
                .ThenByDescending(i => i.IssueDate)
                .ThenByDescending(i => i.CreatedDate)
            : baseQuery
                .OrderByDescending(i => i.IssueDate)
                .ThenByDescending(i => i.CreatedDate);

        var rows = await orderedQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(i => new
            {
                Invoice = i,
                HasXml = i.Files.Any(f => !f.Deleted && f.FileType == InvoiceFileType.XML),
                HasPdf = i.Files.Any(f => !f.Deleted && f.FileType == InvoiceFileType.PDF)
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(r => new InvoiceListItemDto(
            Id: r.Invoice.Id,
            Direction: r.Invoice.Direction.ToString(),
            InvoiceType: r.Invoice.InvoiceType,
            TemplateCode: r.Invoice.TemplateCode,
            SerialCode: r.Invoice.SerialCode,
            InvoiceNumber: r.Invoice.InvoiceNumber,
            IssueDate: r.Invoice.IssueDate,
            SigningTime: r.Invoice.SigningTime,
            Mccqt: r.Invoice.Mccqt,
            LookupCode: r.Invoice.LookupCode,
            SellerTaxCode: _dataMaskingService.MaskTaxCode(r.Invoice.SellerTaxCode, shouldMask) ?? r.Invoice.SellerTaxCode,
            SellerName: r.Invoice.SellerName,
            BuyerTaxCode: _dataMaskingService.MaskTaxCode(r.Invoice.BuyerTaxCode, shouldMask),
            BuyerName: r.Invoice.BuyerName,
            CurrencyCode: r.Invoice.CurrencyCode,
            ExchangeRate: r.Invoice.ExchangeRate,
            TotalBeforeTax: r.Invoice.TotalBeforeTax,
            TotalDiscount: r.Invoice.TotalDiscount,
            TotalVat: r.Invoice.TotalVat,
            TotalAmount: r.Invoice.TotalAmount,
            TotalAmountVnd: r.Invoice.TotalAmountVnd,
            LifecycleStatus: r.Invoice.LifecycleStatus.ToString(),
            AuditStatus: r.Invoice.AuditStatus.ToString(),
            HasXml: r.HasXml,
            HasPdf: r.HasPdf,
            CreatedAt: r.Invoice.CreatedDate,
            IsDeleted: r.Invoice.Deleted,
            DeletedReason: r.Invoice.DeletedReason,
            DeletedAt: r.Invoice.DeletedAt)).ToList();

        return new InvoiceListResponse(items, totalCount, totalAmountSum, page, pageSize, unconvertedInvoiceCount);
    }

    public async Task<InvoiceDetailDto> GetByIdAsync(Guid invoiceId, CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();
        var (_, settings) = await GetCompanyAndSettingsAsync(companyId, cancellationToken);
        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);

        var invoice = await _dbContext.Invoices
            .AsNoTracking()
            .Include(i => i.Items)
            .Include(i => i.Files)
            .Include(i => i.AuditChecks)
            .FirstOrDefaultAsync(i => i.Id == invoiceId && i.CompanyId == companyId && !i.Deleted, cancellationToken)
            ?? throw new NotFoundException($"Invoice '{invoiceId}' was not found.", "INVOICE_NOT_FOUND");

        return InvoiceAuditPersistenceHelper.MapToDetailDto(invoice, _dataMaskingService, shouldMask);
    }

    public async Task<InvoiceAuditHistoryDto> GetAuditHistoryAsync(Guid invoiceId, CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();
        var (_, settings) = await GetCompanyAndSettingsAsync(companyId, cancellationToken);
        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);

        var invoiceExists = await _dbContext.Invoices
            .AsNoTracking()
            .AnyAsync(i => i.Id == invoiceId && i.CompanyId == companyId && !i.Deleted, cancellationToken);
        if (!invoiceExists)
        {
            throw new NotFoundException($"Invoice '{invoiceId}' was not found.", "INVOICE_NOT_FOUND");
        }

        var checks = await _dbContext.AuditChecks
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.InvoiceId == invoiceId)
            .OrderByDescending(c => c.RunNo)
            .ThenBy(c => c.CheckCode)
            .ToListAsync(cancellationToken);

        var runs = checks
            .GroupBy(c => c.RunNo)
            .OrderByDescending(group => group.Key)
            .Select(group => new AuditRunDto(
                RunNo: group.Key,
                CheckedAt: group.Max(c => c.CheckedAt),
                ContainsCurrentChecks: group.Any(c => !c.Deleted),
                Checks: group
                    .OrderBy(c => c.CheckCode)
                    .Select(c => new AuditHistoryCheckDto(
                        c.Id,
                        c.RunNo,
                        c.CheckCode.ToString(),
                        c.Status.ToString(),
                        _dataMaskingService.MaskText(c.Message, shouldMask) ?? c.Message,
                        _dataMaskingService.MaskDetailsJson(c.DetailsJson, shouldMask),
                        c.CheckedAt,
                        IsCurrent: !c.Deleted,
                        SupersededAt: c.Deleted ? c.UpdatedDate : null))
                    .ToList()))
            .ToList();

        return new InvoiceAuditHistoryDto(invoiceId, runs);
    }

    public async Task<InvoiceDetailDto> AttachXmlAsync(
        Guid invoiceId,
        UploadFileInput file,
        CancellationToken cancellationToken = default)
    {
        var (companyId, userId) = RequireAuthenticatedContext();
        var (company, settings) = await GetCompanyAndSettingsAsync(companyId, cancellationToken);
        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);

        var validated = _fileSecurityGuard.ValidateFile(file.FileName, file.Content);
        if (validated.Kind != DetectedFileKind.Xml)
        {
            throw new DomainException("XML_FILE_REQUIRED", "Only a valid .xml e-invoice file can be attached.", 400);
        }

        var invoice = await _dbContext.Invoices
            .Include(i => i.Items)
            .Include(i => i.Files)
            .Include(i => i.AuditChecks)
            .FirstOrDefaultAsync(i => i.Id == invoiceId && i.CompanyId == companyId && !i.Deleted, cancellationToken)
            ?? throw new NotFoundException($"Invoice '{invoiceId}' was not found.", "INVOICE_NOT_FOUND");

        if (invoice.ActiveFiles.Any(f => f.FileType == InvoiceFileType.XML))
        {
            throw new DomainException("XML_ALREADY_ATTACHED", "This invoice already has an original XML file attached.", 400);
        }

        var auditResult = await _xmlAuditEngine.AuditAsync(
            validated.Content,
            new XmlAuditContext(
                Direction: invoice.Direction,
                CompanyTaxCode: company.TaxCode,
                CompanyLegacyTaxCode: company.LegacyTaxCode,
                RoundingTolerance: settings.RoundingTolerance),
            cancellationToken);

        var parsed = auditResult.Invoice;

        if (!InvoiceAuditPersistenceHelper.IsManualPlaceholder(invoice))
        {
            var lookupMatches = !string.IsNullOrWhiteSpace(invoice.LookupCode) &&
                                !string.IsNullOrWhiteSpace(parsed.LookupCode) &&
                                string.Equals(invoice.LookupCode.Trim(), parsed.LookupCode.Trim(), StringComparison.OrdinalIgnoreCase);

            var keyMatches = InvoiceAuditPersistenceHelper.KeysMatch(
                invoice.SellerTaxCode,
                invoice.TemplateCode,
                invoice.SerialCode,
                invoice.InvoiceNumber,
                parsed.Seller.TaxCode ?? string.Empty,
                parsed.TemplateCode,
                parsed.SerialCode,
                parsed.InvoiceNumber);

            if (!keyMatches && !lookupMatches)
            {
                throw new DomainException(
                    "INVOICE_KEY_MISMATCH",
                    $"Attached XML key ({parsed.GetInvoiceKey()}) does not match target invoice ({invoice.GetInvoiceKey()}).",
                    400);
            }
        }

        var duplicateOther = await InvoiceAuditPersistenceHelper.FindMatchingActiveInvoiceAsync(
            _dbContext,
            companyId,
            parsed.Seller.TaxCode,
            parsed.TemplateCode,
            parsed.SerialCode,
            parsed.InvoiceNumber,
            parsed.LookupCode,
            excludeInvoiceId: invoice.Id,
            cancellationToken: cancellationToken);

        if (duplicateOther is not null)
        {
            throw new DuplicateInvoiceException(parsed.GetInvoiceKey());
        }

        var sha256 = InvoiceAuditPersistenceHelper.ComputeSha256Hex(validated.Content);
        var isReuploadOfArchivedObject = await _dbContext.InvoiceFiles
            .AsNoTracking()
            .AnyAsync(f => f.Sha256Hash == sha256 && f.Invoice.CompanyId == companyId, cancellationToken);

        await using var xmlStream = new MemoryStream(validated.Content, writable: false);
        var stored = await _fileStorage.UploadAsync(
            companyId,
            "xml",
            "application/xml",
            xmlStream,
            DateTimeOffset.UtcNow,
            cancellationToken);

        try
        {
            var checks = InvoiceAuditPersistenceHelper.BuildAuditCheckEntities(
                invoice.Id,
                auditResult.Checks,
                auditResult.SellerCertificate);

            var pdfFile = invoice.ActiveFiles
                .OrderByDescending(f => f.UploadedAt)
                .FirstOrDefault(f => f.FileType == InvoiceFileType.PDF);
            if (pdfFile is not null)
            {
                var pdfBytes = await DownloadAllBytesAsync(pdfFile.ObjectKey, cancellationToken);
                var pdfExtraction = _pdfParser.Extract(pdfBytes);
                var crossCheck = _pdfXmlCrossChecker.CrossCheck(pdfExtraction, parsed, settings.RoundingTolerance);
                checks.AddRange(InvoiceAuditPersistenceHelper.BuildAuditCheckEntities(invoice.Id, new[] { crossCheck.Check }));
            }

            var replacementItems = InvoiceAuditPersistenceHelper.BuildInvoiceItems(invoice.Id, parsed);

            await _dbContext.ExecuteInTransactionAsync(async ct =>
            {
                InvoiceAuditPersistenceHelper.ApplyParsedXmlToInvoice(invoice, auditResult);
                await InvoiceAuditPersistenceHelper.SupersedeAuditRecordsAsync(
                    _dbContext,
                    invoice,
                    checks,
                    supersededChecks: _ => true,
                    replacementItems,
                    ct);

                var attachedXmlFile = new InvoiceFile
                {
                    InvoiceId = invoice.Id,
                    FileType = InvoiceFileType.XML,
                    OriginalFilename = InvoiceAuditPersistenceHelper.Truncate(validated.FileName, 255) ?? "invoice.xml",
                    ObjectKey = stored.ObjectKey,
                    Sha256Hash = stored.Sha256Hash,
                    FileSizeBytes = stored.FileSizeBytes,
                    UploadedBy = userId,
                    UploadedAt = DateTimeOffset.UtcNow
                };
                _dbContext.InvoiceFiles.Add(attachedXmlFile);
                if (!invoice.Files.Contains(attachedXmlFile))
                {
                    invoice.Files.Add(attachedXmlFile);
                }

                invoice.AuditStatus = InvoiceAuditPersistenceHelper.ComputeOverallStatus(invoice.ActiveAuditChecks, hasXml: true);

                await _dbContext.SaveChangesAsync(ct);
                await InvoiceLifecycleSynchronizer.SynchronizeAsync(_dbContext, invoice, ct);

                await _auditLogService.WriteAsync(
                    companyId,
                    userId,
                    "VERIFY",
                    "Invoice",
                    invoice.Id.ToString(),
                    new { action = "ATTACH_XML", filename = validated.FileName, auditStatus = invoice.AuditStatus.ToString() },
                    _currentUser.IpAddress,
                    ct);

                return invoice.AuditStatus;
            }, cancellationToken);
        }
        catch
        {
            if (!isReuploadOfArchivedObject)
            {
                try
                {
                    await _fileStorage.DeleteIfExistsAsync(stored.ObjectKey, CancellationToken.None);
                }
                catch
                {
                }
            }

            throw;
        }

        return InvoiceAuditPersistenceHelper.MapToDetailDto(invoice, _dataMaskingService, shouldMask);
    }

    public async Task<InvoiceDetailDto> UpdateManualKeyAsync(
        Guid invoiceId,
        ManualKeyRequest request,
        CancellationToken cancellationToken = default)
    {
        await ValidationHelper.ValidateAndThrowDomainAsync(_manualKeyValidator, request, cancellationToken);

        var (companyId, userId) = RequireAuthenticatedContext();
        var (_, settings) = await GetCompanyAndSettingsAsync(companyId, cancellationToken);
        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);

        var invoice = await _dbContext.Invoices
            .Include(i => i.Items)
            .Include(i => i.Files)
            .Include(i => i.AuditChecks)
            .FirstOrDefaultAsync(i => i.Id == invoiceId && i.CompanyId == companyId && !i.Deleted, cancellationToken)
            ?? throw new NotFoundException($"Invoice '{invoiceId}' was not found.", "INVOICE_NOT_FOUND");

        var normTaxCode = TaxCodeNormalizer.Normalize(request.SellerTaxCode)!;
        var normTemplate = request.TemplateCode.Trim().ToUpperInvariant();
        var normSerial = request.SerialCode.Trim().ToUpperInvariant();
        var normNumber = request.InvoiceNumber.Trim();
        var key = new InvoiceKey(normTaxCode, normTemplate, normSerial, normNumber);

        var existingOther = await InvoiceAuditPersistenceHelper.FindMatchingActiveInvoiceAsync(
            _dbContext,
            companyId,
            normTaxCode,
            normTemplate,
            normSerial,
            normNumber,
            request.LookupCode,
            excludeInvoiceId: invoice.Id,
            cancellationToken: cancellationToken);

        if (existingOther is not null)
        {
            if (existingOther.Direction != invoice.Direction)
            {
                throw new DomainException(
                    "DIRECTION_MISMATCH",
                    $"Hóa đơn '{key}' đã tồn tại ở chiều {existingOther.Direction}, không thể ghép cặp từ chiều {invoice.Direction}.",
                    409);
            }

            var currentHasXml = invoice.ActiveFiles.Any(f => f.FileType == InvoiceFileType.XML);
            var currentPdf = invoice.ActiveFiles
                .OrderByDescending(f => f.UploadedAt)
                .FirstOrDefault(f => f.FileType == InvoiceFileType.PDF);
            var otherHasXml = existingOther.ActiveFiles.Any(f => f.FileType == InvoiceFileType.XML);
            var otherHasPdf = existingOther.ActiveFiles.Any(f => f.FileType == InvoiceFileType.PDF);

            if (!currentHasXml && currentPdf is not null && otherHasXml && !otherHasPdf)
            {
                var xmlFile = existingOther.ActiveFiles.First(f => f.FileType == InvoiceFileType.XML);
                var xmlBytes = await DownloadAllBytesAsync(xmlFile.ObjectKey, cancellationToken);
                var pdfBytes = await DownloadAllBytesAsync(currentPdf.ObjectKey, cancellationToken);
                var parsedXml = _xmlInvoiceParser.Parse(xmlBytes);
                var pdfExtraction = _pdfParser.Extract(pdfBytes);
                var crossCheck = _pdfXmlCrossChecker.CrossCheck(pdfExtraction, parsedXml, settings.RoundingTolerance);
                var newCrossChecks = InvoiceAuditPersistenceHelper.BuildAuditCheckEntities(
                    existingOther.Id,
                    new[] { crossCheck.Check });

                await _dbContext.ExecuteInTransactionAsync(async ct =>
                {
                    currentPdf.InvoiceId = existingOther.Id;
                    existingOther.Files.Add(currentPdf);
                    invoice.Files.Remove(currentPdf);

                    invoice.Deleted = true;
                    invoice.DeletedReason = $"Auto-paired into invoice {existingOther.Id} via manual key input.";
                    invoice.DeletedBy = userId;
                    invoice.DeletedAt = DateTimeOffset.UtcNow;

                    await InvoiceAuditPersistenceHelper.SupersedeAuditRecordsAsync(
                        _dbContext,
                        existingOther,
                        newCrossChecks,
                        supersededChecks: check => check.CheckCode == AuditCheckCode.PDF_CROSSCHECK,
                        replacementItems: null,
                        ct);

                    existingOther.AuditStatus = InvoiceAuditPersistenceHelper.ComputeOverallStatus(
                        existingOther.ActiveAuditChecks,
                        hasXml: true);

                    await _dbContext.SaveChangesAsync(ct);
                    await InvoiceLifecycleSynchronizer.SynchronizeAsync(_dbContext, existingOther, ct);

                    await _auditLogService.WriteAsync(
                        companyId,
                        userId,
                        "VERIFY",
                        "Invoice",
                        existingOther.Id.ToString(),
                        new { action = "MANUAL_KEY_AUTO_PAIR", mergedFromInvoiceId = invoice.Id, key = key.ToCompositeKey() },
                        _currentUser.IpAddress,
                        ct);

                    return existingOther.AuditStatus;
                }, cancellationToken);

                return InvoiceAuditPersistenceHelper.MapToDetailDto(existingOther, _dataMaskingService, shouldMask);
            }

            throw new DuplicateInvoiceException(key);
        }

        invoice.SellerTaxCode = normTaxCode;
        invoice.TemplateCode = normTemplate;
        invoice.SerialCode = normSerial;
        invoice.InvoiceNumber = normNumber;
        invoice.IssueDate = request.IssueDate;
        invoice.TotalAmount = request.TotalAmount;
        invoice.RecalculateVndTotals();
        if (!string.IsNullOrWhiteSpace(request.SellerName))
        {
            invoice.SellerName = request.SellerName.Trim();
        }
        else if (invoice.AuditStatus == AuditStatus.MANUAL_REVIEW)
        {
            invoice.SellerName = "Chờ dữ liệu XML gốc";
        }

        if (!string.IsNullOrWhiteSpace(request.LookupCode))
        {
            invoice.LookupCode = request.LookupCode.Trim();
        }

        if (invoice.AuditStatus == AuditStatus.MANUAL_REVIEW &&
            !invoice.ActiveFiles.Any(f => f.FileType == InvoiceFileType.XML))
        {
            invoice.AuditStatus = AuditStatus.PENDING_XML;
        }

        await _dbContext.ExecuteInTransactionAsync(async ct =>
        {
            await _dbContext.SaveChangesAsync(ct);
            await InvoiceLifecycleSynchronizer.SynchronizeAsync(_dbContext, invoice, ct);
            return invoice.LifecycleStatus;
        }, cancellationToken);

        await _auditLogService.WriteAsync(
            companyId,
            userId,
            "VERIFY",
            "Invoice",
            invoice.Id.ToString(),
            new { action = "MANUAL_KEY_UPDATE", key = key.ToCompositeKey(), auditStatus = invoice.AuditStatus.ToString() },
            _currentUser.IpAddress,
            cancellationToken);

        return InvoiceAuditPersistenceHelper.MapToDetailDto(invoice, _dataMaskingService, shouldMask);
    }

    public async Task<InvoiceDetailDto> RetryChecksAsync(Guid invoiceId, CancellationToken cancellationToken = default)
    {
        var (companyId, userId) = RequireAuthenticatedContext();
        var (company, settings) = await GetCompanyAndSettingsAsync(companyId, cancellationToken);
        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);

        var invoice = await _dbContext.Invoices
            .Include(i => i.Items)
            .Include(i => i.Files)
            .Include(i => i.AuditChecks)
            .FirstOrDefaultAsync(i => i.Id == invoiceId && i.CompanyId == companyId && !i.Deleted, cancellationToken)
            ?? throw new NotFoundException($"Invoice '{invoiceId}' was not found.", "INVOICE_NOT_FOUND");

        var xmlFile = invoice.ActiveFiles.FirstOrDefault(f => f.FileType == InvoiceFileType.XML)
            ?? throw new DomainException("XML_REQUIRED_FOR_RETRY", "Cannot retry verification checks because this invoice has no XML file attached.", 400);

        var xmlBytes = await DownloadAllBytesAsync(xmlFile.ObjectKey, cancellationToken);
        var auditResult = await _xmlAuditEngine.AuditAsync(
            xmlBytes,
            new XmlAuditContext(
                Direction: invoice.Direction,
                CompanyTaxCode: company.TaxCode,
                CompanyLegacyTaxCode: company.LegacyTaxCode,
                RoundingTolerance: settings.RoundingTolerance),
            cancellationToken);

        var checks = InvoiceAuditPersistenceHelper.BuildAuditCheckEntities(
            invoice.Id,
            auditResult.Checks,
            auditResult.SellerCertificate);

        var pdfFile = invoice.ActiveFiles
            .OrderByDescending(f => f.UploadedAt)
            .FirstOrDefault(f => f.FileType == InvoiceFileType.PDF);
        if (pdfFile is not null)
        {
            var pdfBytes = await DownloadAllBytesAsync(pdfFile.ObjectKey, cancellationToken);
            var pdfExtraction = _pdfParser.Extract(pdfBytes);
            var crossCheck = _pdfXmlCrossChecker.CrossCheck(pdfExtraction, auditResult.Invoice, settings.RoundingTolerance);
            checks.AddRange(InvoiceAuditPersistenceHelper.BuildAuditCheckEntities(invoice.Id, new[] { crossCheck.Check }));
        }

        await _dbContext.ExecuteInTransactionAsync(async ct =>
        {
            await InvoiceAuditPersistenceHelper.SupersedeAuditRecordsAsync(
                _dbContext,
                invoice,
                checks,
                supersededChecks: _ => true,
                replacementItems: null,
                ct);

            invoice.AuditStatus = InvoiceAuditPersistenceHelper.ComputeOverallStatus(invoice.ActiveAuditChecks, hasXml: true);

            await _dbContext.SaveChangesAsync(ct);
            await InvoiceLifecycleSynchronizer.SynchronizeAsync(_dbContext, invoice, ct);

            await _auditLogService.WriteAsync(
                companyId,
                userId,
                "VERIFY",
                "Invoice",
                invoice.Id.ToString(),
                new { action = "RETRY_CHECKS", auditStatus = invoice.AuditStatus.ToString() },
                _currentUser.IpAddress,
                ct);

            return invoice.AuditStatus;
        }, cancellationToken);

        return InvoiceAuditPersistenceHelper.MapToDetailDto(invoice, _dataMaskingService, shouldMask);
    }

    public async Task<SoftDeleteInvoiceResponse> SoftDeleteAsync(
        Guid invoiceId,
        SoftDeleteInvoiceRequest request,
        CancellationToken cancellationToken = default)
    {
        await ValidationHelper.ValidateAndThrowDomainAsync(_softDeleteValidator, request, cancellationToken);

        var (companyId, userId) = RequireAuthenticatedContext();

        var invoice = await _dbContext.Invoices
            .FirstOrDefaultAsync(i => i.Id == invoiceId && i.CompanyId == companyId && !i.Deleted, cancellationToken)
            ?? throw new NotFoundException($"Invoice '{invoiceId}' was not found.", "INVOICE_NOT_FOUND");

        var now = DateTimeOffset.UtcNow;
        var reason = request.Reason.Trim();

        await _dbContext.ExecuteInTransactionAsync(async ct =>
        {
            invoice.Deleted = true;
            invoice.DeletedReason = reason;
            invoice.DeletedBy = userId;
            invoice.DeletedAt = now;

            await _dbContext.SaveChangesAsync(ct);
            await InvoiceLifecycleSynchronizer.SynchronizeAsync(_dbContext, invoice, ct);

            await _auditLogService.WriteAsync(
                companyId,
                userId,
                "SOFT_DELETE",
                "Invoice",
                invoice.Id.ToString(),
                new
                {
                    reason,
                    sellerTaxCode = invoice.SellerTaxCode,
                    templateCode = invoice.TemplateCode,
                    serialCode = invoice.SerialCode,
                    invoiceNumber = invoice.InvoiceNumber
                },
                _currentUser.IpAddress,
                ct);

            return invoice.Id;
        }, cancellationToken);

        return new SoftDeleteInvoiceResponse(invoice.Id, invoice.Deleted, reason, now);
    }

    public async Task<RestoreInvoiceResponse> RestoreAsync(
        Guid invoiceId,
        CancellationToken cancellationToken = default)
    {
        var (companyId, userId) = RequireAuthenticatedContext();
        if (_currentUser.Role != UserRole.ADMIN)
        {
            throw new DomainException(
                "FORBIDDEN",
                "Only administrators can restore soft-deleted invoices.",
                403);
        }

        var invoice = await _dbContext.Invoices
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(i => i.Id == invoiceId && i.CompanyId == companyId, cancellationToken)
            ?? throw new NotFoundException($"Invoice '{invoiceId}' was not found.", "INVOICE_NOT_FOUND");

        if (!invoice.Deleted)
        {
            throw new DomainException(
                "INVOICE_NOT_DELETED",
                "Invoice is already active and does not need restoration.",
                400);
        }

        var hasExactKeyConflict = await _dbContext.Invoices
            .AsNoTracking()
            .AnyAsync(i => i.CompanyId == companyId &&
                           !i.Deleted &&
                           i.Id != invoice.Id &&
                           i.SellerTaxCode == invoice.SellerTaxCode &&
                           i.TemplateCode == invoice.TemplateCode &&
                           i.SerialCode == invoice.SerialCode &&
                           i.InvoiceNumber == invoice.InvoiceNumber,
                cancellationToken);

        if (hasExactKeyConflict)
        {
            throw new DuplicateInvoiceException(invoice.GetInvoiceKey());
        }

        var conflictingActive = await InvoiceAuditPersistenceHelper.FindMatchingActiveInvoiceAsync(
            _dbContext,
            companyId,
            invoice.SellerTaxCode,
            invoice.TemplateCode,
            invoice.SerialCode,
            invoice.InvoiceNumber,
            lookupCode: null,
            excludeInvoiceId: invoice.Id,
            cancellationToken: cancellationToken);

        if (conflictingActive is not null)
        {
            throw new DuplicateInvoiceException(invoice.GetInvoiceKey());
        }

        var previousDeletedReason = invoice.DeletedReason;
        var previousDeletedAt = invoice.DeletedAt;
        var now = DateTimeOffset.UtcNow;

        await _dbContext.ExecuteInTransactionAsync(async ct =>
        {
            invoice.Deleted = false;
            invoice.DeletedReason = null;
            invoice.DeletedBy = null;
            invoice.DeletedAt = null;

            await _dbContext.SaveChangesAsync(ct);
            await InvoiceLifecycleSynchronizer.SynchronizeAsync(_dbContext, invoice, ct);

            await _auditLogService.WriteAsync(
                companyId,
                userId,
                "RESTORE",
                "Invoice",
                invoice.Id.ToString(),
                new
                {
                    previousDeletedReason,
                    previousDeletedAt,
                    sellerTaxCode = invoice.SellerTaxCode,
                    templateCode = invoice.TemplateCode,
                    serialCode = invoice.SerialCode,
                    invoiceNumber = invoice.InvoiceNumber
                },
                _currentUser.IpAddress,
                ct);

            return invoice.Id;
        }, cancellationToken);

        return new RestoreInvoiceResponse(invoice.Id, invoice.Deleted, now);
    }

    public async Task<BinaryFileResponse> DownloadFileAsync(
        Guid invoiceId,
        Guid fileId,
        CancellationToken cancellationToken = default)
    {
        var (companyId, userId) = RequireRawFileAccess();

        var file = await _dbContext.InvoiceFiles
            .AsNoTracking()
            .Where(f => f.Id == fileId &&
                        f.InvoiceId == invoiceId &&
                        f.Invoice.CompanyId == companyId &&
                        !f.Invoice.Deleted)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException($"File '{fileId}' was not found for invoice '{invoiceId}'.", "FILE_NOT_FOUND");

        var bytes = await DownloadAllBytesAsync(file.ObjectKey, cancellationToken);
        var contentType = file.FileType == InvoiceFileType.XML ? "application/xml" : "application/pdf";

        await _auditLogService.WriteAsync(
            companyId,
            userId,
            "DOWNLOAD",
            "InvoiceFile",
            file.Id.ToString(),
            new { invoiceId, filename = file.OriginalFilename, fileType = file.FileType.ToString() },
            _currentUser.IpAddress,
            cancellationToken);

        return new BinaryFileResponse(bytes, contentType, file.OriginalFilename);
    }

    public async Task<BinaryFileResponse> ExportZipAsync(
        ExportZipRequest request,
        CancellationToken cancellationToken = default)
    {
        var (companyId, userId) = RequireRawFileAccess();
        await ValidationHelper.ValidateAndThrowDomainAsync(_exportZipValidator, request, cancellationToken);

        var distinctIds = request.InvoiceIds.Distinct().ToList();

        var invoices = await _dbContext.Invoices
            .AsNoTracking()
            .Include(i => i.Files)
            .Where(i => i.CompanyId == companyId && !i.Deleted && distinctIds.Contains(i.Id))
            .OrderBy(i => i.IssueDate)
            .ThenBy(i => i.InvoiceNumber)
            .ToListAsync(cancellationToken);

        if (invoices.Count == 0)
        {
            throw new NotFoundException("No active invoices matched the requested IDs.", "INVOICES_NOT_FOUND");
        }

        using var memoryStream = new MemoryStream();
        var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var invoice in invoices)
            {
                var safeTax = SanitizePathSegment(invoice.SellerTaxCode);
                var folderPrefix = $"{invoice.IssueDate:yyyy}/{invoice.IssueDate:MM}/{safeTax}";

                foreach (var file in invoice.ActiveFiles.OrderBy(f => f.FileType))
                {
                    var bytes = await DownloadAllBytesAsync(file.ObjectKey, cancellationToken);
                    var baseName = SanitizeFileName(file.OriginalFilename);
                    var entryPath = BuildUniqueEntryPath(usedPaths, folderPrefix, baseName);

                    var entry = archive.CreateEntry(entryPath, CompressionLevel.Optimal);
                    await using var entryStream = entry.Open();
                    await entryStream.WriteAsync(bytes, cancellationToken);
                }
            }
        }

        var zipBytes = memoryStream.ToArray();
        var zipFileName = $"einvoices_export_{DateTime.UtcNow:yyyyMMdd_HHmmss}.zip";

        await _auditLogService.WriteAsync(
            companyId,
            userId,
            "DOWNLOAD",
            "InvoiceBatchExport",
            null,
            new { invoiceCount = invoices.Count, fileCount = usedPaths.Count, filename = zipFileName },
            _currentUser.IpAddress,
            cancellationToken);

        return new BinaryFileResponse(zipBytes, "application/zip", zipFileName);
    }

    private async Task<byte[]> DownloadAllBytesAsync(string objectKey, CancellationToken cancellationToken)
    {
        await using var stream = await _fileStorage.DownloadAsync(objectKey, cancellationToken);
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, cancellationToken);
        return ms.ToArray();
    }

    private async Task<(Company Company, CompanySettings Settings)> GetCompanyAndSettingsAsync(
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var company = await _dbContext.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
            ?? throw new NotFoundException("Company profile was not found.", "COMPANY_NOT_FOUND");

        return (company, CompanySettings.Parse(company.SettingsJson));
    }

    public static bool CanAccessRawFiles(UserRole? role) =>
        role is UserRole.ADMIN or UserRole.ACCOUNTANT;

    private (Guid CompanyId, Guid UserId) RequireRawFileAccess()
    {
        var context = RequireAuthenticatedContext();
        if (!CanAccessRawFiles(_currentUser.Role))
        {
            throw new ForbiddenDomainException(
                "Only administrators and accountants can download original invoice files or export them as ZIP; original XML/PDF files contain unmasked personal tax codes and bank accounts.");
        }

        return context;
    }

    private (Guid CompanyId, Guid UserId) RequireAuthenticatedContext()
    {
        if (!_currentUser.IsAuthenticated || !_currentUser.CompanyId.HasValue || !_currentUser.UserId.HasValue)
        {
            throw new UnauthorizedDomainException("Authenticated user context is required.");
        }

        return (_currentUser.CompanyId.Value, _currentUser.UserId.Value);
    }

    private static string SanitizePathSegment(string? segment)
    {
        var cleaned = new string((segment ?? "UNKNOWN")
            .Where(c => char.IsLetterOrDigit(c) || c is '-' or '_')
            .ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "UNKNOWN" : cleaned;
    }

    private static string SanitizeFileName(string? fileName)
    {
        var name = Path.GetFileName((fileName ?? "file").Replace('\\', '/'));
        var cleaned = new string(name
            .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)
            .ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "file" : cleaned;
    }

    private static string BuildUniqueEntryPath(HashSet<string> usedPaths, string folderPrefix, string fileName)
    {
        var candidate = $"{folderPrefix}/{fileName}";
        if (usedPaths.Add(candidate))
        {
            return candidate;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        var suffix = 2;
        while (true)
        {
            candidate = $"{folderPrefix}/{stem}_{suffix}{ext}";
            if (usedPaths.Add(candidate))
            {
                return candidate;
            }

            suffix++;
        }
    }
}
