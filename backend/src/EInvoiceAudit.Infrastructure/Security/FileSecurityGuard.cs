using System.IO.Compression;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.Infrastructure.Security;

public sealed class FileSecurityGuard : IFileSecurityGuard
{
    private const int HeaderProbeLength = 128;
    private const int CopyBufferSize = 81_920;

    private static readonly byte[] PdfMagic = "%PDF-"u8.ToArray();
    private static readonly byte[] ZipMagic = { 0x50, 0x4B, 0x03, 0x04 };
    private static readonly byte[] Utf8Bom = { 0xEF, 0xBB, 0xBF };
    private static readonly byte[][] XmlMagics =
    {
        "<?xml"u8.ToArray(),
        "<HDon"u8.ToArray(),
        "<TDiep"u8.ToArray()
    };

    private readonly UploadLimitsOptions _limits;
    private readonly ILogger<FileSecurityGuard> _logger;

    public FileSecurityGuard(IOptions<UploadLimitsOptions> limits, ILogger<FileSecurityGuard> logger)
    {
        _limits = limits.Value;
        _logger = logger;
    }

    public DetectedFileKind DetectKind(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith(PdfMagic))
        {
            return DetectedFileKind.Pdf;
        }

        if (header.StartsWith(ZipMagic))
        {
            return DetectedFileKind.Zip;
        }

        var span = header.StartsWith(Utf8Bom) ? header[Utf8Bom.Length..] : header;
        var index = 0;
        while (index < span.Length && span[index] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            index++;
        }

        span = span[index..];
        foreach (var magic in XmlMagics)
        {
            if (span.StartsWith(magic))
            {
                return DetectedFileKind.Xml;
            }
        }

        return DetectedFileKind.Unknown;
    }

    public ValidatedFile ValidateFile(string fileName, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var safeName = SanitizeFileName(fileName);

        if (content.Length == 0)
        {
            throw new SecurityValidationException("EMPTY_FILE", $"File '{safeName}' is empty.");
        }

        var kind = DetectKind(content.AsSpan(0, Math.Min(content.Length, HeaderProbeLength)));
        var maxBytes = kind == DetectedFileKind.Zip ? _limits.MaxZipUncompressedBytes : _limits.MaxFileBytes;
        if (content.LongLength > maxBytes)
        {
            throw new SecurityValidationException(
                "FILE_TOO_LARGE",
                $"File '{safeName}' exceeds the maximum allowed size of {maxBytes / (1024 * 1024)} MB.");
        }

        if (kind == DetectedFileKind.Unknown)
        {
            throw new SecurityValidationException(
                "INVALID_MAGIC_BYTES",
                $"File '{safeName}' is not a valid XML, PDF or ZIP document (magic bytes check failed).");
        }

        EnsureExtensionMatches(safeName, kind);
        return new ValidatedFile(safeName, kind, content);
    }

    public UploadBatchBudget CreateBatchBudget() =>
        new(_limits.MaxBatchFiles, _limits.MaxBatchUncompressedBytes);

    public UploadLimitsSnapshot DescribeLimits() => new(
        _limits.MaxFileBytes,
        _limits.MaxZipUncompressedBytes,
        _limits.MaxZipEntries,
        _limits.MaxBatchFiles,
        _limits.MaxBatchUncompressedBytes);

    public Task<ZipExtractionResult> ExtractZipAsync(Stream zipStream, CancellationToken cancellationToken = default) =>
        ExtractZipAsync(zipStream, null, cancellationToken);

    public async Task<ZipExtractionResult> ExtractZipAsync(
        Stream zipStream,
        UploadBatchBudget? batchBudget,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(zipStream);

        try
        {
            return await ExtractEntriesAsync(zipStream, batchBudget, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException)
        {
            throw new SecurityValidationException("INVALID_ZIP_ARCHIVE", "The ZIP archive is corrupted or unreadable.", ex);
        }
    }

    private async Task<ZipExtractionResult> ExtractEntriesAsync(
        Stream zipStream,
        UploadBatchBudget? batchBudget,
        CancellationToken cancellationToken)
    {
        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true))
        {
            var entries = archive.Entries;
            if (entries.Count > _limits.MaxZipEntries)
            {
                _logger.LogWarning("SECURITY: ZIP rejected with {EntryCount} entries (limit {Limit}).", entries.Count, _limits.MaxZipEntries);
                throw new SecurityValidationException(
                    "ZIP_TOO_MANY_ENTRIES",
                    $"ZIP archive contains {entries.Count} entries, exceeding the limit of {_limits.MaxZipEntries}.");
            }

            foreach (var entry in entries)
            {
                ValidateEntryPath(entry.FullName);
            }

            long declaredTotal = 0;
            foreach (var entry in entries)
            {
                declaredTotal += Math.Max(0, entry.Length);
                if (declaredTotal > _limits.MaxZipUncompressedBytes)
                {
                    _logger.LogWarning("SECURITY: ZIP bomb suspected (declared uncompressed size {Size} bytes).", declaredTotal);
                    throw ZipBombException();
                }
            }

            if (batchBudget is not null)
            {
                ReserveBatchCapacity(batchBudget, entries, declaredTotal);
            }

            var files = new List<ValidatedFile>();
            var rejected = new List<RejectedZipEntry>();
            long totalUncompressed = 0;
            var buffer = new byte[CopyBufferSize];

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var normalizedName = entry.FullName.Replace('\\', '/');
                if (IsDirectoryOrSystemEntry(normalizedName, entry.Name))
                {
                    continue;
                }

                var fileName = Path.GetFileName(normalizedName);
                if (entry.Length > _limits.MaxFileBytes)
                {
                    rejected.Add(new RejectedZipEntry(normalizedName, "FILE_TOO_LARGE", "Entry exceeds the per-file size limit."));
                    continue;
                }

                if (entry.IsEncrypted)
                {
                    throw new SecurityValidationException(
                        "ZIP_PASSWORD_PROTECTED",
                        $"ZIP entry '{normalizedName}' is password protected and cannot be read.");
                }

                await using var entryStream = entry.Open();
                using var output = new MemoryStream();
                long entryBytes = 0;
                var entryTooLarge = false;
                int read;
                while ((read = await entryStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
                {
                    totalUncompressed += read;
                    entryBytes += read;

                    if (batchBudget is not null)
                    {
                        ReserveStreamedBatchBytes(batchBudget, read, normalizedName);
                    }

                    if (totalUncompressed > _limits.MaxZipUncompressedBytes)
                    {
                        _logger.LogWarning("SECURITY: ZIP bomb detected while streaming entry '{Entry}'.", normalizedName);
                        throw ZipBombException();
                    }

                    if (entryBytes > _limits.MaxFileBytes)
                    {
                        entryTooLarge = true;
                        break;
                    }

                    output.Write(buffer, 0, read);
                }

                if (entryTooLarge)
                {
                    rejected.Add(new RejectedZipEntry(normalizedName, "FILE_TOO_LARGE", "Entry exceeds the per-file size limit."));
                    continue;
                }

                var bytes = output.ToArray();
                if (bytes.Length == 0)
                {
                    rejected.Add(new RejectedZipEntry(normalizedName, "EMPTY_FILE", "Entry is empty."));
                    continue;
                }

                var kind = DetectKind(bytes.AsSpan(0, Math.Min(bytes.Length, HeaderProbeLength)));
                switch (kind)
                {
                    case DetectedFileKind.Unknown:
                        rejected.Add(new RejectedZipEntry(normalizedName, "INVALID_MAGIC_BYTES", "Entry is not a valid XML or PDF document."));
                        continue;
                    case DetectedFileKind.Zip:
                        rejected.Add(new RejectedZipEntry(normalizedName, "NESTED_ZIP_NOT_ALLOWED", "Nested ZIP archives are not allowed."));
                        continue;
                }

                if (!ExtensionMatches(fileName, kind))
                {
                    rejected.Add(new RejectedZipEntry(normalizedName, "INVALID_MAGIC_BYTES", "Entry extension does not match its content (spoofed extension)."));
                    continue;
                }

                files.Add(new ValidatedFile(fileName, kind, bytes));
            }

            return new ZipExtractionResult(files, rejected, totalUncompressed);
        }
    }

    private void ReserveBatchCapacity(
        UploadBatchBudget batchBudget,
        IReadOnlyCollection<ZipArchiveEntry> entries,
        long declaredTotal)
    {
        var fileEntryCount = entries.Count(e => !IsDirectoryOrSystemEntry(e.FullName.Replace('\\', '/'), e.Name));
        try
        {
            batchBudget.ReserveFiles(fileEntryCount);
            batchBudget.EnsureBytesAvailable(declaredTotal);
        }
        catch (SecurityValidationException ex)
        {
            _logger.LogWarning(
                "SECURITY: upload batch limit {ErrorCode} reached before extracting a ZIP with {EntryCount} entries and {Declared} declared bytes.",
                ex.ErrorCode,
                fileEntryCount,
                declaredTotal);
            throw;
        }
    }

    private void ReserveStreamedBatchBytes(UploadBatchBudget batchBudget, int read, string entryName)
    {
        try
        {
            batchBudget.ReserveBytes(read);
        }
        catch (SecurityValidationException)
        {
            _logger.LogWarning(
                "SECURITY: upload batch uncompressed limit reached while streaming ZIP entry '{Entry}'.",
                entryName);
            throw;
        }
    }

    private void ValidateEntryPath(string entryFullName)
    {
        var normalized = (entryFullName ?? string.Empty).Replace('\\', '/');

        var isTraversal =
            normalized.Contains("..", StringComparison.Ordinal) ||
            normalized.StartsWith('/') ||
            normalized.Contains(':', StringComparison.Ordinal) ||
            normalized.Contains('\0', StringComparison.Ordinal);

        if (!isTraversal)
        {
            var virtualRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "einvoice-zip-root")) + Path.DirectorySeparatorChar;
            var resolved = Path.GetFullPath(Path.Combine(virtualRoot, normalized));
            isTraversal = !resolved.StartsWith(virtualRoot, StringComparison.OrdinalIgnoreCase);
        }

        if (isTraversal)
        {
            _logger.LogWarning("SECURITY: Zip Slip path traversal detected in entry '{Entry}'. ZIP processing aborted.", entryFullName);
            throw new SecurityValidationException(
                "ZIP_SLIP_DETECTED",
                $"ZIP entry '{entryFullName}' attempts path traversal outside the extraction directory.");
        }
    }

    private SecurityValidationException ZipBombException() => new(
        "ZIP_BOMB_DETECTED",
        $"ZIP archive exceeds the maximum uncompressed size of {_limits.MaxZipUncompressedBytes / (1024 * 1024)} MB.");

    private static bool IsDirectoryOrSystemEntry(string normalizedName, string entryName) =>
        normalizedName.EndsWith('/') ||
        string.IsNullOrEmpty(entryName) ||
        normalizedName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) ||
        entryName.StartsWith('.');

    private static void EnsureExtensionMatches(string fileName, DetectedFileKind kind)
    {
        if (!ExtensionMatches(fileName, kind))
        {
            throw new SecurityValidationException(
                "INVALID_MAGIC_BYTES",
                $"File '{fileName}' extension does not match its actual content type ({kind}).");
        }
    }

    private static bool ExtensionMatches(string fileName, DetectedFileKind kind)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return kind switch
        {
            DetectedFileKind.Xml => extension == ".xml",
            DetectedFileKind.Pdf => extension == ".pdf",
            DetectedFileKind.Zip => extension == ".zip",
            _ => false
        };
    }

    private static string SanitizeFileName(string? fileName)
    {
        var name = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/'));
        return string.IsNullOrWhiteSpace(name) ? "unnamed" : name;
    }
}
