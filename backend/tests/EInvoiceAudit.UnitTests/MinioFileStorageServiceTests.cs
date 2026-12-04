using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Minio;
using Minio.DataModel;
using Minio.DataModel.Args;
using Minio.DataModel.Response;
using Minio.Exceptions;

namespace EInvoiceAudit.UnitTests;

public class MinioFileStorageServiceTests
{
    [Fact]
    public async Task UploadAsync_Should_AutoCreate_Missing_Bucket_Compute_Sha256_And_Download_Exact_Bytes()
    {
        var fake = FakeMinioClientProxy.Create();
        var service = new MinioFileStorageService(
            fake.Client,
            Options.Create(new MinioOptions { Bucket = "einvoice-files" }),
            NullLogger<MinioFileStorageService>.Instance);

        var companyId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var payload = Encoding.UTF8.GetBytes("<HDon><TTChung><SHDon>00000913</SHDon></TTChung></HDon>");
        var expectedSha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var timestamp = new DateTimeOffset(2026, 11, 27, 8, 0, 0, TimeSpan.Zero);

        await using var uploadStream = new MemoryStream(payload);
        var stored = await service.UploadAsync(companyId, ".XML", "application/xml", uploadStream, timestamp);

        fake.MakeBucketCalls.Should().Be(1);
        fake.Buckets.Should().Contain("einvoice-files");
        stored.Sha256Hash.Should().Be(expectedSha256);
        stored.FileSizeBytes.Should().Be(payload.LongLength);
        stored.ObjectKey.Should().Be($"{companyId:D}/2026/11/{expectedSha256}.xml");

        // Second upload should reuse cached bucket check without calling MakeBucketAsync again
        await using var secondStream = new MemoryStream(payload);
        await service.UploadAsync(companyId, "xml", "application/xml", secondStream, timestamp);
        fake.MakeBucketCalls.Should().Be(1);

        (await service.ExistsAsync(stored.ObjectKey)).Should().BeTrue();

        await using var downloaded = await service.DownloadAsync(stored.ObjectKey);
        using var copy = new MemoryStream();
        await downloaded.CopyToAsync(copy);
        copy.ToArray().Should().Equal(payload);
    }

    [Fact]
    public async Task DownloadAsync_Should_Throw_NotFoundException_When_Object_Missing()
    {
        var fake = FakeMinioClientProxy.Create();
        fake.Buckets.Add("einvoice-files");

        var service = new MinioFileStorageService(
            fake.Client,
            Options.Create(new MinioOptions { Bucket = "einvoice-files" }),
            NullLogger<MinioFileStorageService>.Instance);

        var act = () => service.DownloadAsync("missing/object.xml");
        await act.Should().ThrowAsync<NotFoundException>();
        (await service.ExistsAsync("missing/object.xml")).Should().BeFalse();
    }

    [Fact]
    public async Task DeleteIfExistsAsync_Should_Remove_Existing_Object_And_Be_Idempotent_When_Missing()
    {
        var fake = FakeMinioClientProxy.Create();
        var service = new MinioFileStorageService(
            fake.Client,
            Options.Create(new MinioOptions { Bucket = "einvoice-files" }),
            NullLogger<MinioFileStorageService>.Instance);

        var companyId = Guid.NewGuid();
        var payload = Encoding.UTF8.GetBytes("<HDon/>");
        await using var uploadStream = new MemoryStream(payload);
        var stored = await service.UploadAsync(companyId, "xml", "application/xml", uploadStream);

        (await service.ExistsAsync(stored.ObjectKey)).Should().BeTrue();

        await service.DeleteIfExistsAsync(stored.ObjectKey);
        (await service.ExistsAsync(stored.ObjectKey)).Should().BeFalse();

        // Calling again on already-deleted object must be idempotent (no exception)
        await service.DeleteIfExistsAsync(stored.ObjectKey);
        await service.DeleteIfExistsAsync("non-existent/key.xml");
    }

    public class FakeMinioClientProxy : DispatchProxy
    {
        public HashSet<string> Buckets { get; } = new(StringComparer.Ordinal);
        public ConcurrentDictionary<string, byte[]> Objects { get; } = new(StringComparer.Ordinal);
        public int MakeBucketCalls { get; private set; }
        public IMinioClient Client => (IMinioClient)(object)this;

        public static FakeMinioClientProxy Create()
        {
            var proxy = Create<IMinioClient, FakeMinioClientProxy>();
            return (FakeMinioClientProxy)(object)proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            args ??= Array.Empty<object?>();

            switch (targetMethod.Name)
            {
                case nameof(IMinioClient.BucketExistsAsync):
                {
                    var bucket = GetPropertyValue<string>(args[0]!, "BucketName");
                    return Task.FromResult(Buckets.Contains(bucket));
                }
                case nameof(IMinioClient.MakeBucketAsync):
                {
                    var bucket = GetPropertyValue<string>(args[0]!, "BucketName");
                    Buckets.Add(bucket);
                    MakeBucketCalls++;
                    return Task.CompletedTask;
                }
                case nameof(IMinioClient.PutObjectAsync):
                {
                    var putArgs = args[0]!;
                    var bucket = GetPropertyValue<string>(putArgs, "BucketName");
                    var obj = GetPropertyValue<string>(putArgs, "ObjectName");
                    var stream = GetPropertyValue<Stream>(putArgs, "ObjectStreamData");
                    using var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    Objects[$"{bucket}/{obj}"] = ms.ToArray();
                    return Task.FromResult<PutObjectResponse>(null!);
                }
                case nameof(IMinioClient.StatObjectAsync):
                {
                    var statArgs = args[0]!;
                    var bucket = GetPropertyValue<string>(statArgs, "BucketName");
                    var obj = GetPropertyValue<string>(statArgs, "ObjectName");
                    if (!Buckets.Contains(bucket))
                    {
                        return Task.FromException<ObjectStat>(new BucketNotFoundException(bucket, "Bucket not found"));
                    }
                    if (!Objects.ContainsKey($"{bucket}/{obj}"))
                    {
                        return Task.FromException<ObjectStat>(new ObjectNotFoundException(obj, "Object not found"));
                    }
                    return Task.FromResult<ObjectStat>(null!);
                }
                case nameof(IMinioClient.GetObjectAsync):
                {
                    var getArgs = args[0]!;
                    var bucket = GetPropertyValue<string>(getArgs, "BucketName");
                    var obj = GetPropertyValue<string>(getArgs, "ObjectName");
                    if (!Objects.TryGetValue($"{bucket}/{obj}", out var data))
                    {
                        return Task.FromException<ObjectStat>(new ObjectNotFoundException(obj, "Object not found"));
                    }

                    var callback = GetPropertyValue<object?>(getArgs, "CallBack");
                    using var ms = new MemoryStream(data);
                    if (callback is Func<Stream, CancellationToken, Task> asyncCallback)
                    {
                        asyncCallback(ms, CancellationToken.None).GetAwaiter().GetResult();
                    }
                    else if (callback is Action<Stream> syncCallback)
                    {
                        syncCallback(ms);
                    }
                    return Task.FromResult<ObjectStat>(null!);
                }
                case nameof(IMinioClient.RemoveObjectAsync):
                {
                    var removeArgs = args[0]!;
                    var bucket = GetPropertyValue<string>(removeArgs, "BucketName");
                    var obj = GetPropertyValue<string>(removeArgs, "ObjectName");
                    if (!Buckets.Contains(bucket))
                    {
                        return Task.FromException(new BucketNotFoundException(bucket, "Bucket not found"));
                    }
                    Objects.TryRemove($"{bucket}/{obj}", out _);
                    return Task.CompletedTask;
                }
                default:
                    throw new NotImplementedException($"Method '{targetMethod.Name}' is not mocked.");
            }
        }

        private static T GetPropertyValue<T>(object target, string propertyName)
        {
            var prop = target.GetType().GetProperty(
                propertyName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop is null)
            {
                throw new InvalidOperationException($"Property '{propertyName}' not found on '{target.GetType().Name}'.");
            }

            return (T)prop.GetValue(target)!;
        }
    }
}
