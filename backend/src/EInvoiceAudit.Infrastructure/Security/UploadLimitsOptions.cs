namespace EInvoiceAudit.Infrastructure.Security;

public sealed class UploadLimitsOptions
{
    public long MaxFileBytes { get; set; } = 10L * 1024 * 1024;
    public long MaxZipUncompressedBytes { get; set; } = 50L * 1024 * 1024;
    public int MaxZipEntries { get; set; } = 200;
    public int MaxBatchFiles { get; set; } = 500;
    public long MaxBatchUncompressedBytes { get; set; } = 200L * 1024 * 1024;
}
