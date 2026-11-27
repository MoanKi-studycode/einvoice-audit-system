namespace EInvoiceAudit.Application.Common.Models;

public enum DetectedFileKind
{
    Unknown,
    Xml,
    Pdf,
    Zip
}

public sealed record ValidatedFile(
    string FileName,
    DetectedFileKind Kind,
    byte[] Content);

public sealed record RejectedZipEntry(
    string EntryName,
    string ErrorCode,
    string Reason);

public sealed record ZipExtractionResult(
    IReadOnlyList<ValidatedFile> Files,
    IReadOnlyList<RejectedZipEntry> Rejected,
    long TotalUncompressedBytes);
