using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Reconciliation;

public sealed class ReconciliationService : IReconciliationService
{
    public const string StatusMismatchGdtCancelledCode = "STATUS_MISMATCH_GDT_CANCELLED";
    public const string StatusMismatchGdtReplacedCode = "STATUS_MISMATCH_GDT_REPLACED";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly byte[] ZipMagic = { 0x50, 0x4B, 0x03, 0x04 };

    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IGdtExcelParser _gdtExcelParser;
    private readonly IGdtZipXmlParser _gdtZipXmlParser;
    private readonly IDataMaskingService _dataMaskingService;
    private readonly IAuditLogService _auditLogService;

    public ReconciliationService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        IGdtExcelParser gdtExcelParser,
        IGdtZipXmlParser gdtZipXmlParser,
        IDataMaskingService dataMaskingService,
        IAuditLogService auditLogService)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _gdtExcelParser = gdtExcelParser;
        _gdtZipXmlParser = gdtZipXmlParser;
        _dataMaskingService = dataMaskingService;
        _auditLogService = auditLogService;
    }

    public async Task<ReconciliationRunResponse> RunAsync(
        ReconciliationRunRequest request,
        CancellationToken cancellationToken = default)
    {
        var (companyId, userId) = RequireAuthenticatedContext();

        if (request.PeriodFrom > request.PeriodTo)
        {
            throw new DomainException("INVALID_PERIOD", "periodFrom must be earlier than or equal to periodTo.", 400);
        }

        if (request.FileContent is null || request.FileContent.Length == 0)
        {
            throw new DomainException("EMPTY_FILE", "GDT reconciliation file cannot be empty.", 400);
        }

        if (request.FileContent.Length < ZipMagic.Length || !request.FileContent.AsSpan(0, ZipMagic.Length).SequenceEqual(ZipMagic))
        {
            throw new DomainException("INVALID_MAGIC_BYTES", "GDT reconciliation file must be a valid .xlsx or .zip file.", 400);
        }

        var ext = Path.GetExtension(request.FileName).ToLowerInvariant();
        ReconciliationSourceFormat sourceFormat;
        IReadOnlyList<GdtInvoiceRecord> gdtRecords;

        await using var stream = new MemoryStream(request.FileContent, writable: false);
        if (ext == ".xlsx")
        {
            sourceFormat = ReconciliationSourceFormat.GDT_EXCEL;
            gdtRecords = _gdtExcelParser.Parse(stream);
        }
        else if (ext == ".zip")
        {
            sourceFormat = ReconciliationSourceFormat.GDT_ZIP_XML;
            gdtRecords = await _gdtZipXmlParser.ParseAsync(stream, cancellationToken);
        }
        else
        {
            throw new DomainException("UNSUPPORTED_RECONCILIATION_FORMAT", "Only GDT .xlsx or .zip files are supported.", 400);
        }

        var company = await _dbContext.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
            ?? throw new NotFoundException("Company profile was not found.", "COMPANY_NOT_FOUND");
        var settings = CompanySettings.Parse(company.SettingsJson);
        var tolerance = settings.RoundingTolerance;

        var internalInvoices = await _dbContext.Invoices
            .AsNoTracking()
            .Where(i => i.CompanyId == companyId &&
                        !i.IsDeleted &&
                        i.Direction == request.Direction &&
                        i.IssueDate >= request.PeriodFrom &&
                        i.IssueDate <= request.PeriodTo)
            .OrderBy(i => i.IssueDate)
            .ThenBy(i => i.InvoiceNumber)
            .ToListAsync(cancellationToken);

        // Build 1-to-1 lookup keyed by normalized (sellerTaxCode, templateCode, serialCode, normalizedInvoiceNumber)
        var gdtByKey = new Dictionary<string, GdtInvoiceRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var rec in gdtRecords)
        {
            var key = BuildNormalizedKey(rec.SellerTaxCode, rec.TemplateCode, rec.SerialCode, rec.InvoiceNumber);
            gdtByKey.TryAdd(key, rec);
        }

        var matched = new List<ReconciliationMatchedItemDto>();
        var missingInInternal = new List<ReconciliationMissingInternalItemDto>();
        var missingOrMismatchInGdt = new List<ReconciliationMismatchItemDto>();
        var consumedGdtKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var inv in internalInvoices)
        {
            var invKey = BuildNormalizedKey(inv.SellerTaxCode, inv.TemplateCode, inv.SerialCode, inv.InvoiceNumber);

            if (!gdtByKey.TryGetValue(invKey, out var gdtMatch))
            {
                missingOrMismatchInGdt.Add(new ReconciliationMismatchItemDto(
                    InternalInvoiceId: inv.Id,
                    SellerTaxCode: inv.SellerTaxCode,
                    SellerName: inv.SellerName,
                    TemplateCode: inv.TemplateCode,
                    SerialCode: inv.SerialCode,
                    InvoiceNumber: inv.InvoiceNumber,
                    IssueDate: inv.IssueDate,
                    InternalTotalAmount: inv.TotalAmount,
                    GdtTotalAmount: null,
                    ReasonCode: "MISSING_IN_GDT",
                    ReasonMessage: "Invoice exists in internal records but was not found in the GDT export.",
                    AuditStatus: inv.AuditStatus.ToString(),
                    GdtStatus: null));
                continue;
            }

            consumedGdtKeys.Add(invKey);

            var gdtLifecycle = ClassifyGdtLifecycleStatus(gdtMatch.InvoiceStatus);
            if (inv.LifecycleStatus == LifecycleStatus.ORIGINAL && gdtLifecycle == LifecycleStatus.CANCELLED)
            {
                missingOrMismatchInGdt.Add(new ReconciliationMismatchItemDto(
                    InternalInvoiceId: inv.Id,
                    SellerTaxCode: inv.SellerTaxCode,
                    SellerName: inv.SellerName,
                    TemplateCode: inv.TemplateCode,
                    SerialCode: inv.SerialCode,
                    InvoiceNumber: inv.InvoiceNumber,
                    IssueDate: inv.IssueDate,
                    InternalTotalAmount: inv.TotalAmount,
                    GdtTotalAmount: gdtMatch.TotalAmount,
                    ReasonCode: StatusMismatchGdtCancelledCode,
                    ReasonMessage: $"Hóa đơn đã bị hủy trên Cổng Thuế (trạng thái CQT: {gdtMatch.InvoiceStatus}) nhưng trong hệ thống vẫn ở trạng thái gốc (ORIGINAL).",
                    AuditStatus: inv.AuditStatus.ToString(),
                    GdtStatus: gdtMatch.InvoiceStatus));
                continue;
            }

            if (inv.LifecycleStatus == LifecycleStatus.ORIGINAL && gdtLifecycle == LifecycleStatus.REPLACED)
            {
                missingOrMismatchInGdt.Add(new ReconciliationMismatchItemDto(
                    InternalInvoiceId: inv.Id,
                    SellerTaxCode: inv.SellerTaxCode,
                    SellerName: inv.SellerName,
                    TemplateCode: inv.TemplateCode,
                    SerialCode: inv.SerialCode,
                    InvoiceNumber: inv.InvoiceNumber,
                    IssueDate: inv.IssueDate,
                    InternalTotalAmount: inv.TotalAmount,
                    GdtTotalAmount: gdtMatch.TotalAmount,
                    ReasonCode: StatusMismatchGdtReplacedCode,
                    ReasonMessage: $"Hóa đơn đã bị thay thế trên Cổng Thuế (trạng thái CQT: {gdtMatch.InvoiceStatus}) nhưng trong hệ thống vẫn ở trạng thái gốc (ORIGINAL).",
                    AuditStatus: inv.AuditStatus.ToString(),
                    GdtStatus: gdtMatch.InvoiceStatus));
                continue;
            }

            var amountDiff = Math.Abs(inv.TotalAmount - gdtMatch.TotalAmount);
            if (amountDiff > tolerance)
            {
                missingOrMismatchInGdt.Add(new ReconciliationMismatchItemDto(
                    InternalInvoiceId: inv.Id,
                    SellerTaxCode: inv.SellerTaxCode,
                    SellerName: inv.SellerName,
                    TemplateCode: inv.TemplateCode,
                    SerialCode: inv.SerialCode,
                    InvoiceNumber: inv.InvoiceNumber,
                    IssueDate: inv.IssueDate,
                    InternalTotalAmount: inv.TotalAmount,
                    GdtTotalAmount: gdtMatch.TotalAmount,
                    ReasonCode: "AMOUNT_MISMATCH",
                    ReasonMessage: $"Total amount differs between internal ({inv.TotalAmount:0.##}) and GDT ({gdtMatch.TotalAmount:0.##}).",
                    AuditStatus: inv.AuditStatus.ToString(),
                    GdtStatus: gdtMatch.InvoiceStatus));
            }
            else
            {
                matched.Add(new ReconciliationMatchedItemDto(
                    InternalInvoiceId: inv.Id,
                    SellerTaxCode: inv.SellerTaxCode,
                    SellerName: inv.SellerName,
                    TemplateCode: inv.TemplateCode,
                    SerialCode: inv.SerialCode,
                    InvoiceNumber: inv.InvoiceNumber,
                    IssueDate: inv.IssueDate,
                    InternalTotalAmount: inv.TotalAmount,
                    GdtTotalAmount: gdtMatch.TotalAmount,
                    AuditStatus: inv.AuditStatus.ToString()));
            }
        }

        foreach (var (key, gdtRec) in gdtByKey)
        {
            if (consumedGdtKeys.Contains(key))
            {
                continue;
            }

            missingInInternal.Add(new ReconciliationMissingInternalItemDto(
                SellerTaxCode: gdtRec.SellerTaxCode,
                SellerName: gdtRec.SellerName,
                TemplateCode: gdtRec.TemplateCode,
                SerialCode: gdtRec.SerialCode,
                InvoiceNumber: gdtRec.InvoiceNumber,
                IssueDate: gdtRec.IssueDate,
                GdtTotalBeforeTax: gdtRec.TotalBeforeTax,
                GdtTotalVat: gdtRec.TotalVat,
                GdtTotalAmount: gdtRec.TotalAmount,
                GdtStatus: gdtRec.InvoiceStatus,
                Mccqt: gdtRec.Mccqt));
        }

        var summary = new ReconciliationSummaryDto(
            GdtTotalCount: gdtByKey.Count,
            InternalTotalCount: internalInvoices.Count,
            MatchedCount: matched.Count,
            MissingInInternalCount: missingInInternal.Count,
            MissingOrMismatchInGdtCount: missingOrMismatchInGdt.Count);

        var details = new PersistedDetails(matched, missingInInternal, missingOrMismatchInGdt);

        var session = new ReconciliationSession
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            SourceFormat = sourceFormat,
            Direction = request.Direction,
            PeriodFrom = request.PeriodFrom,
            PeriodTo = request.PeriodTo,
            SummaryJson = JsonSerializer.Serialize(summary, JsonOptions),
            DetailsJson = JsonSerializer.Serialize(details, JsonOptions),
            CreatedBy = userId,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _dbContext.ReconciliationSessions.Add(session);
        await _dbContext.SaveChangesAsync(cancellationToken);

        await _auditLogService.WriteAsync(
            companyId,
            userId,
            "RECONCILE",
            "ReconciliationSession",
            session.Id.ToString(),
            new
            {
                sourceFormat = sourceFormat.ToString(),
                direction = request.Direction.ToString(),
                periodFrom = request.PeriodFrom.ToString("yyyy-MM-dd"),
                periodTo = request.PeriodTo.ToString("yyyy-MM-dd"),
                summary
            },
            _currentUser.IpAddress,
            cancellationToken);

        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);
        return BuildMaskedResponse(session, summary, details, shouldMask);
    }

    public async Task<IReadOnlyList<ReconciliationSessionListItemDto>> ListSessionsAsync(CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();

        var sessions = await _dbContext.ReconciliationSessions
            .AsNoTracking()
            .Where(s => s.CompanyId == companyId)
            .OrderByDescending(s => s.CreatedAt)
            .Take(50)
            .ToListAsync(cancellationToken);

        return sessions.Select(s =>
        {
            var summary = JsonSerializer.Deserialize<ReconciliationSummaryDto>(s.SummaryJson, JsonOptions)
                ?? new ReconciliationSummaryDto(0, 0, 0, 0, 0);
            return new ReconciliationSessionListItemDto(
                s.Id,
                s.SourceFormat.ToString(),
                s.Direction.ToString(),
                s.PeriodFrom,
                s.PeriodTo,
                summary,
                s.CreatedAt);
        }).ToList();
    }

    public async Task<ReconciliationRunResponse> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var (companyId, _) = RequireAuthenticatedContext();
        var company = await _dbContext.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
            ?? throw new NotFoundException("Company profile was not found.", "COMPANY_NOT_FOUND");
        var settings = CompanySettings.Parse(company.SettingsJson);
        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);

        var session = await _dbContext.ReconciliationSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.CompanyId == companyId, cancellationToken)
            ?? throw new NotFoundException($"Reconciliation session '{sessionId}' was not found.", "SESSION_NOT_FOUND");

        var summary = JsonSerializer.Deserialize<ReconciliationSummaryDto>(session.SummaryJson, JsonOptions)
            ?? new ReconciliationSummaryDto(0, 0, 0, 0, 0);
        var details = JsonSerializer.Deserialize<PersistedDetails>(session.DetailsJson, JsonOptions)
            ?? new PersistedDetails(Array.Empty<ReconciliationMatchedItemDto>(), Array.Empty<ReconciliationMissingInternalItemDto>(), Array.Empty<ReconciliationMismatchItemDto>());

        return BuildMaskedResponse(session, summary, details, shouldMask);
    }

    private ReconciliationRunResponse BuildMaskedResponse(
        ReconciliationSession session,
        ReconciliationSummaryDto summary,
        PersistedDetails details,
        bool shouldMask)
    {
        var matched = shouldMask
            ? details.Matched.Select(m => m with { SellerTaxCode = _dataMaskingService.MaskTaxCode(m.SellerTaxCode, true) ?? m.SellerTaxCode }).ToList()
            : details.Matched;

        var missingInInternal = shouldMask
            ? details.MissingInInternal.Select(m => m with { SellerTaxCode = _dataMaskingService.MaskTaxCode(m.SellerTaxCode, true) ?? m.SellerTaxCode }).ToList()
            : details.MissingInInternal;

        var missingOrMismatch = shouldMask
            ? details.MissingOrMismatchInGdt.Select(m => m with { SellerTaxCode = _dataMaskingService.MaskTaxCode(m.SellerTaxCode, true) ?? m.SellerTaxCode }).ToList()
            : details.MissingOrMismatchInGdt;

        return new ReconciliationRunResponse(
            SessionId: session.Id,
            SourceFormat: session.SourceFormat.ToString(),
            Direction: session.Direction.ToString(),
            PeriodFrom: session.PeriodFrom,
            PeriodTo: session.PeriodTo,
            CreatedAt: session.CreatedAt,
            Summary: summary,
            Matched: matched,
            MissingInInternal: missingInInternal,
            MissingOrMismatchInGdt: missingOrMismatch);
    }

    public static LifecycleStatus? ClassifyGdtLifecycleStatus(string? gdtInvoiceStatus)
    {
        var normalized = VietnameseTextNormalizer.NormalizeName(gdtInvoiceStatus);
        if (normalized.Length == 0)
        {
            return null;
        }

        var padded = $" {normalized} ";
        if (padded.Contains(" HUY ", StringComparison.Ordinal) ||
            normalized.Contains("CANCEL", StringComparison.Ordinal))
        {
            return LifecycleStatus.CANCELLED;
        }

        if (normalized.Contains("THAY THE", StringComparison.Ordinal) ||
            normalized.Contains("REPLACED", StringComparison.Ordinal))
        {
            return LifecycleStatus.REPLACED;
        }

        if (normalized.Contains("DIEU CHINH", StringComparison.Ordinal) ||
            normalized.Contains("ADJUSTED", StringComparison.Ordinal))
        {
            return LifecycleStatus.ADJUSTED;
        }

        return LifecycleStatus.ORIGINAL;
    }

    private static string BuildNormalizedKey(string sellerTaxCode, string templateCode, string serialCode, string invoiceNumber)
    {
        var normTax = TaxCodeNormalizer.Normalize(sellerTaxCode) ?? sellerTaxCode.Trim();
        var normTpl = (templateCode ?? string.Empty).Trim().ToUpperInvariant();
        var normSer = (serialCode ?? string.Empty).Trim().ToUpperInvariant();
        var normNum = InvoiceAuditPersistenceHelper.NormalizeInvoiceNumberForCompare(invoiceNumber);
        return $"{normTax}|{normTpl}|{normSer}|{normNum}";
    }

    private (Guid CompanyId, Guid UserId) RequireAuthenticatedContext()
    {
        if (!_currentUser.IsAuthenticated || !_currentUser.CompanyId.HasValue || !_currentUser.UserId.HasValue)
        {
            throw new UnauthorizedDomainException("Authenticated user context is required.");
        }

        return (_currentUser.CompanyId.Value, _currentUser.UserId.Value);
    }

    private sealed record PersistedDetails(
        IReadOnlyList<ReconciliationMatchedItemDto> Matched,
        IReadOnlyList<ReconciliationMissingInternalItemDto> MissingInInternal,
        IReadOnlyList<ReconciliationMismatchItemDto> MissingOrMismatchInGdt);
}
