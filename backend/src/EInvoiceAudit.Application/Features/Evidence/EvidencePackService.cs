using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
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
using Microsoft.Extensions.Logging;

namespace EInvoiceAudit.Application.Features.Evidence;

public sealed class EvidencePackService : IEvidencePackService
{
    public const string ReportPath = "bien-ban-hau-kiem.pdf";
    public const string ManifestPath = "manifest.json";
    public const string TimestampPath = "manifest.json.tsr";

    private const string CrlHashKey = "crlSha256";

    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IFileStorage _fileStorage;
    private readonly ICrlSnapshotProvider _crlSnapshots;
    private readonly IEvidenceReportRenderer _reportRenderer;
    private readonly IEvidenceTimestampProvider _timestampProvider;
    private readonly IAuditLogService _auditLogService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<EvidencePackService> _logger;

    public EvidencePackService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        IFileStorage fileStorage,
        ICrlSnapshotProvider crlSnapshots,
        IEvidenceReportRenderer reportRenderer,
        IEvidenceTimestampProvider timestampProvider,
        IAuditLogService auditLogService,
        TimeProvider timeProvider,
        ILogger<EvidencePackService> logger)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _fileStorage = fileStorage;
        _crlSnapshots = crlSnapshots;
        _reportRenderer = reportRenderer;
        _timestampProvider = timestampProvider;
        _auditLogService = auditLogService;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<BinaryFileResponse> ExportAsync(Guid invoiceId, CancellationToken cancellationToken = default)
    {
        var (companyId, userId) = RequireRawFileAccess();
        var invoice = await _dbContext.Invoices
            .AsNoTracking()
            .Include(i => i.Files)
            .Include(i => i.AuditChecks)
            .FirstOrDefaultAsync(i => i.Id == invoiceId && i.CompanyId == companyId && !i.Deleted, cancellationToken)
            ?? throw new NotFoundException($"Invoice '{invoiceId}' was not found.", "INVOICE_NOT_FOUND");

        var storedFiles = invoice.ActiveFiles.OrderBy(f => f.FileType).ThenBy(f => f.UploadedAt).ToList();
        if (storedFiles.All(f => f.FileType != InvoiceFileType.XML))
        {
            throw new DomainException(
                "EVIDENCE_PACK_XML_REQUIRED",
                "The evidence pack needs the original XML file, which has not been uploaded for this invoice.",
                409);
        }

        var checks = invoice.ActiveAuditChecks.OrderBy(c => c.CheckCode).ThenByDescending(c => c.RunNo).ToArray();
        var runNos = checks.Select(c => c.RunNo).Distinct().Order().ToArray();
        var createdAt = _timeProvider.GetUtcNow();
        var entries = await LoadOriginalFilesAsync(storedFiles, cancellationToken);
        var missing = new List<EvidenceManifestMissing>();
        if (storedFiles.All(f => f.FileType != InvoiceFileType.PDF))
        {
            missing.Add(new EvidenceManifestMissing("PDF_NOT_AVAILABLE", "Hóa đơn không có tệp PDF trong hệ thống."));
        }

        AddCrls(entries, missing, checks);
        var report = EvidenceReportBuilder.Build(invoice, checks, entries.Select(e => e.File).ToList(), missing, createdAt);
        entries.Insert(0, PackEntry.Create(ReportPath, EvidenceFileKinds.Report, _reportRenderer.Render(report), "Hệ thống tạo khi xuất hồ sơ"));

        var files = entries.Select(e => e.File).ToArray();
        var manifest = new EvidenceManifest(
            EvidenceManifest.CurrentFormatVersion,
            createdAt,
            ApplicationVersion(),
            new EvidenceManifestInvoice(invoice.Id, invoice.TemplateCode, invoice.SerialCode, invoice.InvoiceNumber, invoice.IssueDate),
            new EvidenceManifestAudit(
                runNos,
                checks.Length == 0 ? null : checks.Max(c => c.CheckedAt).ToUniversalTime(),
                invoice.AuditStatus.ToString()),
            files,
            missing,
            Timestamp: null).ToJsonBytes();
        var manifestHash = SHA256.HashData(manifest);
        var timestampToken = await _timestampProvider.RequestTokenAsync(manifestHash, cancellationToken);

        var archive = BuildArchive(entries, manifest, timestampToken, createdAt);
        await _auditLogService.WriteAsync(
            companyId,
            userId,
            "DOWNLOAD",
            "InvoiceEvidencePack",
            invoice.Id.ToString(),
            new { manifestSha256 = Hex(manifestHash), auditRunNos = runNos, fileCount = files.Length },
            _currentUser.IpAddress,
            cancellationToken);

        var name = SafeFileName.From($"ho-so-chung-cu_{invoice.TemplateCode}{invoice.SerialCode}_{invoice.InvoiceNumber}_{createdAt:yyyyMMdd_HHmmss}.zip");
        return new BinaryFileResponse(archive, "application/zip", name);
    }

    private async Task<List<PackEntry>> LoadOriginalFilesAsync(
        IReadOnlyList<InvoiceFile> storedFiles,
        CancellationToken cancellationToken)
    {
        var entries = new List<PackEntry>();
        var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in storedFiles)
        {
            await using var stream = await _fileStorage.DownloadAsync(file.ObjectKey, cancellationToken);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            var content = buffer.ToArray();
            if (!string.Equals(Hex(SHA256.HashData(content)), file.Sha256Hash, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogError("SECURITY: Stored file {FileId} does not match its recorded SHA-256.", file.Id);
                throw new DomainException(
                    "STORED_FILE_HASH_MISMATCH",
                    "A stored original file no longer matches the SHA-256 recorded at upload, so the evidence pack was not created.",
                    409);
            }

            var name = SafeFileName.From(file.OriginalFilename);
            var path = $"original/{name}";
            for (var suffix = 2; !usedPaths.Add(path); suffix++)
            {
                path = $"original/{Path.GetFileNameWithoutExtension(name)}_{suffix}{Path.GetExtension(name)}";
            }

            entries.Add(PackEntry.Create(
                path,
                file.FileType == InvoiceFileType.XML ? EvidenceFileKinds.OriginalXml : EvidenceFileKinds.OriginalPdf,
                content,
                "Tệp gốc đã tải lên"));
        }

        return entries;
    }

    private void AddCrls(List<PackEntry> entries, List<EvidenceManifestMissing> missing, IReadOnlyList<AuditCheck> checks)
    {
        var chainCheck = checks.FirstOrDefault(c => c.CheckCode == AuditCheckCode.CA_CHAIN);
        var used = (ReadDetails(chainCheck?.DetailsJson).GetValueOrDefault(CrlHashKey) ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (used.Count == 0)
        {
            missing.Add(new EvidenceManifestMissing(
                "CRL_USAGE_NOT_RECORDED",
                "Lần hậu kiểm này không ghi lại mã băm của CRL đã dùng, nên hồ sơ không khẳng định CRL nào đã được dùng."));
        }

        var signerCovered = false;
        var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var snapshots = entries
            .Where(e => e.File.Kind == EvidenceFileKinds.OriginalXml)
            .SelectMany(e => _crlSnapshots.FindForSellerSignature(e.Content))
            .OrderBy(s => s.ThisUpdateUtc)
            .ToList();
        foreach (var snapshot in snapshots)
        {
            var hash = Hex(SHA256.HashData(snapshot.Content));
            if (!included.Add(hash))
            {
                continue;
            }

            signerCovered |= snapshot.CoversSigner && used.Contains(hash);
            entries.Add(PackEntry.Create(
                $"crl/{SafeFileName.From($"crl-{snapshot.CrlNumber ?? "khong-so"}-{hash[..12]}.crl")}",
                EvidenceFileKinds.Crl,
                snapshot.Content,
                "Kho CRL của hệ thống",
                used.Contains(hash) ? EvidenceCrlUsages.UsedInAudit : EvidenceCrlUsages.ArchivedSameIssuer,
                new EvidenceManifestCrl(snapshot.Issuer, snapshot.CrlNumber, snapshot.ThisUpdateUtc, snapshot.NextUpdateUtc)));
        }

        var lost = used.Where(hash => !included.Contains(hash)).Select(hash => hash.ToLowerInvariant()).Order(StringComparer.Ordinal).ToList();
        if (lost.Count > 0)
        {
            missing.Add(new EvidenceManifestMissing(
                "CRL_USED_NOT_ARCHIVED",
                $"CRL đã dùng khi hậu kiểm nhưng không có trong kho lưu trữ, SHA-256: {string.Join(", ", lost)}."));
        }

        if (!signerCovered)
        {
            missing.Add(new EvidenceManifestMissing(
                "SIGNER_REVOCATION_DATA_NOT_STORED",
                "Hệ thống không lưu dữ liệu thu hồi (CRL hoặc OCSP) đã dùng cho chính chứng thư của người ký. Hồ sơ chỉ có kết quả kiểm tra."));
        }

        if (included.Count == 0)
        {
            missing.Add(new EvidenceManifestMissing("CRL_NOT_AVAILABLE", "Kho lưu trữ không có CRL nào của nơi cấp chứng thư trong chữ ký này."));
        }
    }

    internal static Dictionary<string, string> ReadDetails(string? detailsJson)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(detailsJson))
        {
            return details;
        }

        try
        {
            using var document = JsonDocument.Parse(detailsJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in document.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String))
                {
                    details[property.Name] = property.Value.GetString()!;
                }
            }
        }
        catch (JsonException)
        {
            return details;
        }

        return details;
    }

    private static byte[] BuildArchive(
        IReadOnlyList<PackEntry> entries,
        byte[] manifest,
        byte[]? timestampToken,
        DateTimeOffset createdAt)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                Write(archive, entry.File.Path, entry.Content, createdAt);
            }

            Write(archive, ManifestPath, manifest, createdAt);
            if (timestampToken is not null)
            {
                Write(archive, TimestampPath, timestampToken, createdAt);
            }
        }

        return output.ToArray();
    }

    private static void Write(ZipArchive archive, string path, byte[] content, DateTimeOffset createdAt)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        entry.LastWriteTime = createdAt.ToOffset(EvidenceReportBuilder.VietnamOffset);
        using var stream = entry.Open();
        stream.Write(content);
    }

    private (Guid CompanyId, Guid UserId) RequireRawFileAccess()
    {
        if (!_currentUser.IsAuthenticated || _currentUser.CompanyId is not { } companyId || _currentUser.UserId is not { } userId)
        {
            throw new UnauthorizedDomainException("Authenticated user context is required.");
        }

        if (!InvoiceService.CanAccessRawFiles(_currentUser.Role))
        {
            throw new ForbiddenDomainException(
                "Only administrators and accountants can export an evidence pack because it contains the unmasked original files.");
        }

        return (companyId, userId);
    }

    private static string ApplicationVersion() =>
        typeof(EvidencePackService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    private static string Hex(byte[] hash) => Convert.ToHexString(hash).ToLower(CultureInfo.InvariantCulture);

    private sealed record PackEntry(EvidenceManifestFile File, byte[] Content)
    {
        public static PackEntry Create(
            string path,
            string kind,
            byte[] content,
            string source,
            string? usage = null,
            EvidenceManifestCrl? crl = null) =>
            new(new EvidenceManifestFile(path, kind, content.LongLength, Hex(SHA256.HashData(content)), source, usage, crl), content);
    }
}
