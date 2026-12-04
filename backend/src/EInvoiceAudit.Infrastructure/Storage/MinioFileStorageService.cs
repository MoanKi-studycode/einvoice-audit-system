using System.Security.Cryptography;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Minio;
using Minio.DataModel.Args;
using Minio.Exceptions;

namespace EInvoiceAudit.Infrastructure.Storage;

public sealed class MinioFileStorageService : IFileStorage
{
    private readonly IMinioClient _minioClient;
    private readonly MinioOptions _options;
    private readonly ILogger<MinioFileStorageService> _logger;
    private readonly SemaphoreSlim _bucketLock = new(1, 1);
    private volatile bool _bucketVerified;

    public MinioFileStorageService(
        IMinioClient minioClient,
        IOptions<MinioOptions> options,
        ILogger<MinioFileStorageService> logger)
    {
        _minioClient = minioClient;
        _options = options.Value;
        _logger = logger;
    }

    public async Task EnsureBucketExistsAsync(CancellationToken cancellationToken = default)
    {
        if (_bucketVerified)
        {
            return;
        }

        await _bucketLock.WaitAsync(cancellationToken);
        try
        {
            if (_bucketVerified)
            {
                return;
            }

            var exists = await _minioClient.BucketExistsAsync(
                new BucketExistsArgs().WithBucket(_options.Bucket),
                cancellationToken);

            if (!exists)
            {
                await _minioClient.MakeBucketAsync(
                    new MakeBucketArgs().WithBucket(_options.Bucket),
                    cancellationToken);

                _logger.LogInformation("Created MinIO bucket '{Bucket}'.", _options.Bucket);
            }

            _bucketVerified = true;
        }
        finally
        {
            _bucketLock.Release();
        }
    }

    public async Task<StoredFileResult> UploadAsync(
        Guid companyId,
        string extension,
        string contentType,
        Stream content,
        DateTimeOffset? timestampUtc = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        var normalizedExt = NormalizeExtension(extension);
        await EnsureBucketExistsAsync(cancellationToken);

        await using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        var fileBytes = buffer.ToArray();

        var sha256Hash = Convert.ToHexString(SHA256.HashData(fileBytes)).ToLowerInvariant();
        var utc = (timestampUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var objectKey = $"{companyId:D}/{utc:yyyy}/{utc:MM}/{sha256Hash}.{normalizedExt}";

        buffer.Position = 0;
        var putArgs = new PutObjectArgs()
            .WithBucket(_options.Bucket)
            .WithObject(objectKey)
            .WithStreamData(buffer)
            .WithObjectSize(fileBytes.LongLength)
            .WithContentType(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);

        await _minioClient.PutObjectAsync(putArgs, cancellationToken);

        return new StoredFileResult(
            ObjectKey: objectKey,
            Sha256Hash: sha256Hash,
            FileSizeBytes: fileBytes.LongLength);
    }

    public async Task<Stream> DownloadAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objectKey);

        try
        {
            await _minioClient.StatObjectAsync(
                new StatObjectArgs()
                    .WithBucket(_options.Bucket)
                    .WithObject(objectKey),
                cancellationToken);

            var output = new MemoryStream();
            await _minioClient.GetObjectAsync(
                new GetObjectArgs()
                    .WithBucket(_options.Bucket)
                    .WithObject(objectKey)
                    .WithCallbackStream(stream => stream.CopyTo(output)),
                cancellationToken);

            output.Position = 0;
            return output;
        }
        catch (ObjectNotFoundException)
        {
            throw new NotFoundException($"Stored file '{objectKey}' was not found.", "FILE_NOT_FOUND");
        }
        catch (BucketNotFoundException)
        {
            throw new NotFoundException($"Storage bucket '{_options.Bucket}' was not found.", "BUCKET_NOT_FOUND");
        }
    }

    public async Task<bool> ExistsAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objectKey);

        try
        {
            await _minioClient.StatObjectAsync(
                new StatObjectArgs()
                    .WithBucket(_options.Bucket)
                    .WithObject(objectKey),
                cancellationToken);
            return true;
        }
        catch (ObjectNotFoundException)
        {
            return false;
        }
        catch (BucketNotFoundException)
        {
            return false;
        }
    }

    public async Task DeleteIfExistsAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(objectKey))
        {
            return;
        }

        try
        {
            await _minioClient.RemoveObjectAsync(
                new RemoveObjectArgs()
                    .WithBucket(_options.Bucket)
                    .WithObject(objectKey),
                cancellationToken);
        }
        catch (ObjectNotFoundException)
        {
            // Object already absent — idempotent rollback cleanup.
        }
        catch (BucketNotFoundException)
        {
            // Bucket absent — nothing to remove.
        }
    }

    private static string NormalizeExtension(string extension)
    {
        var cleaned = (extension ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned.Any(c => !char.IsLetterOrDigit(c)))
        {
            throw new ArgumentException("File extension must be alphanumeric.", nameof(extension));
        }

        return cleaned;
    }
}
