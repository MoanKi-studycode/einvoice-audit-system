namespace EInvoiceAudit.Application.Common.Models;

public static class UploadRequestLimits
{
    public const int MaxRequestMegabytes = 60;
    public const long MaxRequestBytes = MaxRequestMegabytes * 1024L * 1024L;
    public const string PayloadTooLargeErrorCode = "PAYLOAD_TOO_LARGE";
}

public sealed record UploadLimitsSnapshot(
    long MaxFileBytes,
    long MaxZipUncompressedBytes,
    int MaxZipEntries,
    int MaxBatchFiles,
    long MaxBatchUncompressedBytes);
