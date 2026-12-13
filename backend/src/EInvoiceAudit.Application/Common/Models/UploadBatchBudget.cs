using EInvoiceAudit.Domain.Exceptions;

namespace EInvoiceAudit.Application.Common.Models;

public sealed class UploadBatchBudget
{
    public const string TooManyFilesErrorCode = "UPLOAD_BATCH_TOO_MANY_FILES";
    public const string TooLargeErrorCode = "UPLOAD_BATCH_TOO_LARGE";

    public UploadBatchBudget(int maxFiles, long maxUncompressedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFiles);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxUncompressedBytes);
        MaxFiles = maxFiles;
        MaxUncompressedBytes = maxUncompressedBytes;
    }

    public int MaxFiles { get; }
    public long MaxUncompressedBytes { get; }
    public int FilesUsed { get; private set; }
    public long BytesUsed { get; private set; }
    public int RemainingFiles => MaxFiles - FilesUsed;
    public long RemainingBytes => MaxUncompressedBytes - BytesUsed;

    public void EnsureFileCountWithinLimit(int fileCount)
    {
        if (fileCount > MaxFiles)
        {
            throw TooManyFiles(fileCount);
        }
    }

    public void ReserveFiles(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (count > RemainingFiles)
        {
            throw TooManyFiles(FilesUsed + count);
        }

        FilesUsed += count;
    }

    public void EnsureBytesAvailable(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        if (bytes > RemainingBytes)
        {
            throw TooLarge();
        }
    }

    public void ReserveBytes(long bytes)
    {
        EnsureBytesAvailable(bytes);
        BytesUsed += bytes;
    }

    private SecurityValidationException TooManyFiles(int requested) => new(
        TooManyFilesErrorCode,
        $"The upload batch contains {requested} files or ZIP entries, exceeding the batch limit of {MaxFiles}.");

    private SecurityValidationException TooLarge() => new(
        TooLargeErrorCode,
        $"The upload batch exceeds the maximum total uncompressed size of {MaxUncompressedBytes / (1024 * 1024)} MB across all files and ZIP archives.");
}
