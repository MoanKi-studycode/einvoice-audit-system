using System.Buffers.Binary;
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

public class FileSecurityGuardTests
{
    private static FileSecurityGuard CreateGuard(
        long maxFileBytes = 10 * 1024 * 1024,
        long maxZipBytes = 50 * 1024 * 1024,
        int maxZipEntries = 200) =>
        new(
            Options.Create(new UploadLimitsOptions
            {
                MaxFileBytes = maxFileBytes,
                MaxZipUncompressedBytes = maxZipBytes,
                MaxZipEntries = maxZipEntries
            }),
            NullLogger<FileSecurityGuard>.Instance);

    [Fact]
    public void ValidateFile_Should_Accept_Valid_Xml_With_Bom_And_Pdf()
    {
        var guard = CreateGuard();

        var xmlBytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("<HDon></HDon>")).ToArray();
        var validatedXml = guard.ValidateFile("invoice.xml", xmlBytes);
        validatedXml.Kind.Should().Be(DetectedFileKind.Xml);

        var pdfBytes = "%PDF-1.4\n..."u8.ToArray();
        var validatedPdf = guard.ValidateFile("invoice.pdf", pdfBytes);
        validatedPdf.Kind.Should().Be(DetectedFileKind.Pdf);
    }

    [Fact]
    public void ValidateFile_Should_Reject_Spoofed_Extension_And_Invalid_Magic_Bytes()
    {
        var guard = CreateGuard();

        var pdfBytes = "%PDF-1.4\n..."u8.ToArray();
        var spoofedAct = () => guard.ValidateFile("fake.xml", pdfBytes);
        spoofedAct.Should().Throw<SecurityValidationException>()
            .Which.ErrorCode.Should().Be("INVALID_MAGIC_BYTES");

        var exeBytes = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03 };
        var exeAct = () => guard.ValidateFile("malware.pdf", exeBytes);
        exeAct.Should().Throw<SecurityValidationException>()
            .Which.ErrorCode.Should().Be("INVALID_MAGIC_BYTES");
    }

    [Fact]
    public void ValidateFile_Should_Reject_File_Exceeding_Size_Limit()
    {
        var guard = CreateGuard(maxFileBytes: 16);
        var xmlBytes = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><HDon>too long payload</HDon>");

        var act = () => guard.ValidateFile("big.xml", xmlBytes);
        act.Should().Throw<SecurityValidationException>()
            .Which.ErrorCode.Should().Be("FILE_TOO_LARGE");
    }

    [Fact]
    public async Task Zip_Container_Should_Use_The_Zip_Limit_While_Its_Entries_Keep_The_Per_File_Limit()
    {
        var guard = CreateGuard(maxFileBytes: 4096, maxZipBytes: 64 * 1024);
        var pdf = "%PDF-1.4\n"u8.ToArray().Concat(RandomNumberGenerator.GetBytes(3000)).ToArray();
        var oversizedPdf = "%PDF-1.4\n"u8.ToArray().Concat(RandomNumberGenerator.GetBytes(5000)).ToArray();
        using var zipStream = CreateZip(("a.pdf", pdf), ("b.pdf", pdf), ("c.pdf", pdf), ("big.pdf", oversizedPdf));
        zipStream.Length.Should().BeGreaterThan(4096);

        var validated = guard.ValidateFile("invoices.zip", zipStream.ToArray());
        var result = await guard.ExtractZipAsync(new MemoryStream(validated.Content));

        validated.Kind.Should().Be(DetectedFileKind.Zip);
        result.Files.Select(f => f.FileName).Should().Equal("a.pdf", "b.pdf", "c.pdf");
        result.Rejected.Should().ContainSingle(r => r.EntryName == "big.pdf" && r.ErrorCode == "FILE_TOO_LARGE");
    }

    [Fact]
    public void ValidateFile_Should_Reject_Zip_Container_Larger_Than_The_Zip_Limit()
    {
        var guard = CreateGuard(maxFileBytes: 1024, maxZipBytes: 2048);
        using var zipStream = CreateZip(("a.pdf", RandomNumberGenerator.GetBytes(4096)));

        var act = () => guard.ValidateFile("invoices.zip", zipStream.ToArray());
        act.Should().Throw<SecurityValidationException>()
            .Which.ErrorCode.Should().Be("FILE_TOO_LARGE");
    }

    [Theory]
    [InlineData("../../evil.xml")]
    [InlineData("sub/../../escape.xml")]
    [InlineData("/etc/passwd")]
    [InlineData(@"C:\Windows\evil.xml")]
    public async Task ExtractZipAsync_Should_Abort_Immediately_On_ZipSlip_Path_Traversal(string maliciousEntryName)
    {
        var guard = CreateGuard();
        using var zipStream = CreateZip((maliciousEntryName, Encoding.UTF8.GetBytes("<HDon/>")));

        var act = () => guard.ExtractZipAsync(zipStream);
        var ex = await act.Should().ThrowAsync<SecurityValidationException>();
        ex.Which.ErrorCode.Should().Be("ZIP_SLIP_DETECTED");
        ex.Which.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task ExtractZipAsync_Should_Reject_Zip_Exceeding_Max_Entry_Count()
    {
        var guard = CreateGuard(maxZipEntries: 2);
        using var zipStream = CreateZip(
            ("a.xml", "<HDon/>"u8.ToArray()),
            ("b.xml", "<HDon/>"u8.ToArray()),
            ("c.xml", "<HDon/>"u8.ToArray()));

        var act = () => guard.ExtractZipAsync(zipStream);
        var ex = await act.Should().ThrowAsync<SecurityValidationException>();
        ex.Which.ErrorCode.Should().Be("ZIP_TOO_MANY_ENTRIES");
    }

    [Fact]
    public async Task ExtractZipAsync_Should_Reject_ZipBomb_Exceeding_Uncompressed_Limit()
    {
        var guard = CreateGuard(maxFileBytes: 1024 * 1024, maxZipBytes: 1024);
        var repetitiveXml = Encoding.UTF8.GetBytes("<HDon>" + new string('A', 2048) + "</HDon>");
        using var zipStream = CreateZip(("bomb.xml", repetitiveXml));

        var act = () => guard.ExtractZipAsync(zipStream);
        var ex = await act.Should().ThrowAsync<SecurityValidationException>();
        ex.Which.ErrorCode.Should().Be("ZIP_BOMB_DETECTED");
    }

    [Fact]
    public async Task ExtractZipAsync_Should_Extract_Valid_Xml_And_Pdf_And_Reject_Nested_Zip()
    {
        var guard = CreateGuard();
        using var innerZip = CreateZip(("inner.xml", "<HDon/>"u8.ToArray()));
        using var zipStream = CreateZip(
            ("folder/inv1.xml", "<?xml version=\"1.0\"?><HDon/>"u8.ToArray()),
            ("folder/inv1.pdf", "%PDF-1.4\nbody"u8.ToArray()),
            ("nested.zip", innerZip.ToArray()),
            ("__MACOSX/._inv1.xml", new byte[] { 0x00, 0x05 }));

        var result = await guard.ExtractZipAsync(zipStream);

        result.Files.Should().HaveCount(2);
        result.Files.Select(f => f.FileName).Should().BeEquivalentTo(new[] { "inv1.xml", "inv1.pdf" });
        result.Rejected.Should().ContainSingle(r => r.EntryName == "nested.zip" && r.ErrorCode == "NESTED_ZIP_NOT_ALLOWED");
    }

    [Theory]
    [InlineData(14)]
    [InlineData(12)]
    [InlineData(99)]
    public async Task ExtractZipAsync_Should_Reject_An_Unsupported_Compression_Method(ushort method)
    {
        var zip = CreateZip(("inv1.xml", "<HDon/>"u8.ToArray())).ToArray();
        PatchHeaders(zip, localOffset: 8, centralOffset: 10, value: method);

        await AssertRejectedAsync(zip, "INVALID_ZIP_ARCHIVE");
    }

    [Fact]
    public async Task ExtractZipAsync_Should_Reject_Corrupted_Compressed_Data()
    {
        var content = Encoding.UTF8.GetBytes("<HDon>" + string.Join(",", Enumerable.Range(0, 500)) + "</HDon>");
        var zip = CreateZip(("inv1.xml", content)).ToArray();
        var dataStart = 30 + "inv1.xml".Length;
        Array.Fill(zip, (byte)0xFF, dataStart, 200);

        await AssertRejectedAsync(zip, "INVALID_ZIP_ARCHIVE");
    }

    [Fact]
    public async Task ExtractZipAsync_Should_Reject_A_Damaged_Central_Directory()
    {
        var zip = CreateZip(("inv1.xml", "<HDon/>"u8.ToArray())).ToArray();
        zip[zip.AsSpan().IndexOf(CentralHeader)] = 0x00;

        await AssertRejectedAsync(zip, "INVALID_ZIP_ARCHIVE");
    }

    [Fact]
    public async Task ExtractZipAsync_Should_Report_A_Password_Protected_Zip()
    {
        var zip = CreateZip(("inv1.xml", "<HDon/>"u8.ToArray())).ToArray();
        PatchHeaders(zip, localOffset: 6, centralOffset: 8, value: 1);

        await AssertRejectedAsync(zip, "ZIP_PASSWORD_PROTECTED");
    }

    private static readonly byte[] CentralHeader = { 0x50, 0x4B, 0x01, 0x02 };

    private static void PatchHeaders(byte[] zip, int localOffset, int centralOffset, ushort value)
    {
        var central = zip.AsSpan().IndexOf(CentralHeader);
        BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(localOffset), value);
        BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(central + centralOffset), value);
    }

    private static async Task AssertRejectedAsync(byte[] zip, string errorCode)
    {
        var guard = CreateGuard();
        using var stream = new MemoryStream(zip);

        var act = () => guard.ExtractZipAsync(stream);

        var ex = await act.Should().ThrowAsync<SecurityValidationException>();
        ex.Which.ErrorCode.Should().Be(errorCode);
        ex.Which.StatusCode.Should().Be(400);
    }

    private static MemoryStream CreateZip(params (string Name, byte[] Data)[] entries)
    {
        var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(data, 0, data.Length);
            }
        }

        ms.Position = 0;
        return ms;
    }
}
