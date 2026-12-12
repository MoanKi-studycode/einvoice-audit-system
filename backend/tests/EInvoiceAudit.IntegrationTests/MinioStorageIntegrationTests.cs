using System.Security.Cryptography;
using System.Text;
using EInvoiceAudit.Application.Common.Interfaces;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.IntegrationTests;

public class MinioStorageIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    private readonly ApiWebApplicationFactory _factory;

    public MinioStorageIntegrationTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [IntegrationFact]
    public async Task MinioFileStorageService_Should_AutoCreate_Bucket_Upload_And_Download_From_Local_Minio()
    {
        using var _ = _factory.CreateClient();
        var storage = _factory.Services.GetRequiredService<IFileStorage>();

        await storage.EnsureBucketExistsAsync();

        var companyId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var contentBytes = Encoding.UTF8.GetBytes($"<HDon><TestId>{Guid.NewGuid()}</TestId></HDon>");
        var expectedSha256 = Convert.ToHexString(SHA256.HashData(contentBytes)).ToLowerInvariant();
        var timestamp = new DateTimeOffset(2026, 11, 27, 8, 30, 0, TimeSpan.Zero);

        await using var uploadStream = new MemoryStream(contentBytes);
        var stored = await storage.UploadAsync(companyId, "xml", "application/xml", uploadStream, timestamp);

        stored.Sha256Hash.Should().Be(expectedSha256);
        stored.FileSizeBytes.Should().Be(contentBytes.LongLength);
        stored.ObjectKey.Should().Be($"{companyId:D}/2026/11/{expectedSha256}.xml");

        (await storage.ExistsAsync(stored.ObjectKey)).Should().BeTrue();

        await using var downloaded = await storage.DownloadAsync(stored.ObjectKey);
        using var ms = new MemoryStream();
        await downloaded.CopyToAsync(ms);
        ms.ToArray().Should().Equal(contentBytes);
    }
}
