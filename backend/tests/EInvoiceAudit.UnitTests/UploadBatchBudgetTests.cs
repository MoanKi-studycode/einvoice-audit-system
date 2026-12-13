using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Exceptions;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public class UploadBatchBudgetTests
{
    private const int Kb = 1024;

    [Fact]
    public void ReserveFiles_Should_Accumulate_And_Reject_Once_The_Batch_File_Limit_Is_Exceeded()
    {
        var budget = new UploadBatchBudget(maxFiles: 5, maxUncompressedBytes: 10 * Kb);

        budget.ReserveFiles(3);
        budget.ReserveFiles(2);

        budget.FilesUsed.Should().Be(5);
        var act = () => budget.ReserveFiles(1);
        act.Should().Throw<SecurityValidationException>()
            .Which.ErrorCode.Should().Be(UploadBatchBudget.TooManyFilesErrorCode);
        budget.FilesUsed.Should().Be(5);
    }

    [Fact]
    public void ReserveBytes_Should_Accumulate_And_Reject_Once_The_Batch_Size_Limit_Is_Exceeded()
    {
        var budget = new UploadBatchBudget(maxFiles: 5, maxUncompressedBytes: 10 * Kb);

        budget.ReserveBytes(6 * Kb);
        budget.ReserveBytes(4 * Kb);

        var act = () => budget.ReserveBytes(1);
        act.Should().Throw<SecurityValidationException>()
            .Which.ErrorCode.Should().Be(UploadBatchBudget.TooLargeErrorCode);
        budget.BytesUsed.Should().Be(10 * Kb);
    }

    [Fact]
    public void EnsureFileCountWithinLimit_Should_Reject_More_Parts_Than_The_Batch_Allows()
    {
        var budget = new UploadBatchBudget(maxFiles: 3, maxUncompressedBytes: 10 * Kb);

        budget.Invoking(b => b.EnsureFileCountWithinLimit(3)).Should().NotThrow();
        budget.Invoking(b => b.EnsureFileCountWithinLimit(4)).Should().Throw<SecurityValidationException>()
            .Which.ErrorCode.Should().Be(UploadBatchBudget.TooManyFilesErrorCode);
        budget.FilesUsed.Should().Be(0);
    }

    [Fact]
    public async Task Many_Small_Zips_Each_Under_The_Zip_Limit_Should_Be_Rejected_When_Their_Total_Uncompressed_Size_Exceeds_The_Batch_Limit()
    {
        var guard = CreateGuard(maxBatchFiles: 100, maxBatchBytes: 250 * Kb);
        var budget = guard.CreateBatchBudget();
        var zips = Enumerable.Range(1, 3)
            .Select(i => CreateZip(($"invoice-{i}.xml", WhitespaceXml(100 * Kb))))
            .ToList();
        zips.Should().OnlyContain(z => z.Length < 5 * Kb);

        await guard.ExtractZipAsync(new MemoryStream(zips[0]), budget);
        await guard.ExtractZipAsync(new MemoryStream(zips[1]), budget);
        var act = () => guard.ExtractZipAsync(new MemoryStream(zips[2]), budget);

        (await act.Should().ThrowAsync<SecurityValidationException>())
            .Which.ErrorCode.Should().Be(UploadBatchBudget.TooLargeErrorCode);
        budget.BytesUsed.Should().Be(2 * WhitespaceXml(100 * Kb).Length);
    }

    [Fact]
    public async Task Many_Small_Zips_Should_Be_Rejected_When_Their_Total_Entry_Count_Exceeds_The_Batch_Limit()
    {
        var guard = CreateGuard(maxBatchFiles: 5, maxBatchBytes: 10 * Kb * Kb);
        var budget = guard.CreateBatchBudget();
        var first = CreateZip(Entries("a", 3));
        var second = CreateZip(Entries("b", 3));

        var result = await guard.ExtractZipAsync(new MemoryStream(first), budget);
        var act = () => guard.ExtractZipAsync(new MemoryStream(second), budget);

        result.Files.Should().HaveCount(3);
        (await act.Should().ThrowAsync<SecurityValidationException>())
            .Which.ErrorCode.Should().Be(UploadBatchBudget.TooManyFilesErrorCode);
        budget.FilesUsed.Should().Be(3);
    }

    [Fact]
    public async Task A_Zip_That_Cannot_Fit_The_Remaining_Budget_Should_Be_Rejected_Before_Any_Entry_Data_Is_Read()
    {
        var guard = CreateGuard(maxBatchFiles: 100, maxBatchBytes: 300 * Kb);
        var budget = guard.CreateBatchBudget();
        budget.ReserveBytes(200 * Kb);
        var incompressibleZip = CreateZip(("noise.xml", IncompressibleXml(256 * Kb)));
        await using var counting = new ReadCountingStream(new MemoryStream(incompressibleZip));

        var act = () => guard.ExtractZipAsync(counting, budget);

        (await act.Should().ThrowAsync<SecurityValidationException>())
            .Which.ErrorCode.Should().Be(UploadBatchBudget.TooLargeErrorCode);
        counting.BytesRead.Should().BeLessThan(incompressibleZip.Length / 4);
        budget.BytesUsed.Should().Be(200 * Kb);
        budget.FilesUsed.Should().Be(1);
    }

    [Fact]
    public async Task Extraction_Should_Charge_Every_Uncompressed_Byte_And_File_To_The_Batch()
    {
        var guard = CreateGuard(maxBatchFiles: 100, maxBatchBytes: 10 * Kb * Kb);
        var budget = guard.CreateBatchBudget();
        var entries = Entries("c", 2);
        var expectedBytes = entries.Sum(e => (long)e.Data.Length);

        var result = await guard.ExtractZipAsync(new MemoryStream(CreateZip(entries)), budget);

        result.Files.Should().HaveCount(2);
        budget.FilesUsed.Should().Be(2);
        budget.BytesUsed.Should().Be(expectedBytes);
    }

    [Fact]
    public async Task Extraction_Without_A_Batch_Budget_Should_Keep_The_Per_Zip_Behaviour()
    {
        var guard = CreateGuard(maxBatchFiles: 1, maxBatchBytes: Kb);

        var result = await guard.ExtractZipAsync(new MemoryStream(CreateZip(Entries("d", 3))));

        result.Files.Should().HaveCount(3);
    }

    [Fact]
    public void CreateBatchBudget_Should_Use_The_Configured_Limits()
    {
        var budget = CreateGuard(maxBatchFiles: 42, maxBatchBytes: 7 * Kb).CreateBatchBudget();

        budget.MaxFiles.Should().Be(42);
        budget.MaxUncompressedBytes.Should().Be(7 * Kb);
    }

    [Fact]
    public void Default_Upload_Limits_Should_Bound_A_Whole_Batch()
    {
        var defaults = new UploadLimitsOptions();

        defaults.MaxBatchFiles.Should().Be(500);
        defaults.MaxBatchUncompressedBytes.Should().Be(200L * Kb * Kb);
    }

    private static FileSecurityGuard CreateGuard(int maxBatchFiles, long maxBatchBytes) =>
        new(
            Options.Create(new UploadLimitsOptions
            {
                MaxFileBytes = 10L * Kb * Kb,
                MaxZipUncompressedBytes = 50L * Kb * Kb,
                MaxZipEntries = 200,
                MaxBatchFiles = maxBatchFiles,
                MaxBatchUncompressedBytes = maxBatchBytes
            }),
            NullLogger<FileSecurityGuard>.Instance);

    private static (string Name, byte[] Data)[] Entries(string prefix, int count) =>
        Enumerable.Range(1, count)
            .Select(i => ($"{prefix}-{i}.xml", Encoding.UTF8.GetBytes($"<?xml version=\"1.0\"?><HDon>{prefix}{i}</HDon>")))
            .ToArray();

    private static byte[] WhitespaceXml(int totalBytes)
    {
        var head = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><HDon>");
        var tail = Encoding.UTF8.GetBytes("</HDon>");
        var body = Enumerable.Repeat((byte)' ', totalBytes - head.Length - tail.Length);
        return head.Concat(body).Concat(tail).ToArray();
    }

    private static byte[] IncompressibleXml(int totalBytes)
    {
        var head = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><HDon>");
        var noise = RandomNumberGenerator.GetBytes(totalBytes - head.Length);
        return head.Concat(noise).ToArray();
    }

    private static byte[] CreateZip(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                using var entryStream = entry.Open();
                entryStream.Write(data);
            }
        }

        return stream.ToArray();
    }

    private sealed class ReadCountingStream(Stream inner) : Stream
    {
        public long BytesRead { get; private set; }
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            BytesRead += read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            BytesRead += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void Flush() => inner.Flush();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
