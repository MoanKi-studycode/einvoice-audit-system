namespace EInvoiceAudit.Application.Common.Interfaces;

public sealed record StoredFileResult(
    string ObjectKey,
    string Sha256Hash,
    long FileSizeBytes);

public interface IFileStorage
{
    Task EnsureBucketExistsAsync(CancellationToken cancellationToken = default);

    Task<StoredFileResult> UploadAsync(
        Guid companyId,
        string extension,
        string contentType,
        Stream content,
        DateTimeOffset? timestampUtc = null,
        CancellationToken cancellationToken = default);

    Task<Stream> DownloadAsync(string objectKey, CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(string objectKey, CancellationToken cancellationToken = default);

    Task DeleteIfExistsAsync(string objectKey, CancellationToken cancellationToken = default);
}
