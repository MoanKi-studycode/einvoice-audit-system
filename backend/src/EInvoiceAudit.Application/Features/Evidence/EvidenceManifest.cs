using System.Text.Encodings.Web;
using System.Text.Json;

namespace EInvoiceAudit.Application.Features.Evidence;

public static class EvidenceFileKinds
{
    public const string Report = "AUDIT_REPORT";
    public const string OriginalXml = "ORIGINAL_XML";
    public const string OriginalPdf = "ORIGINAL_PDF";
    public const string Crl = "CRL";
}

public static class EvidenceCrlUsages
{
    public const string UsedInAudit = "USED_IN_AUDIT";
    public const string ArchivedSameIssuer = "ARCHIVED_SAME_ISSUER";
}

public sealed record EvidenceManifest(
    string FormatVersion,
    DateTimeOffset CreatedAtUtc,
    string ApplicationVersion,
    EvidenceManifestInvoice Invoice,
    EvidenceManifestAudit Audit,
    IReadOnlyList<EvidenceManifestFile> Files,
    IReadOnlyList<EvidenceManifestMissing> Missing,
    string? Timestamp)
{
    public const string CurrentFormatVersion = "1.0";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public byte[] ToJsonBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Options);
}

public sealed record EvidenceManifestInvoice(
    Guid Id,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly IssueDate);

public sealed record EvidenceManifestAudit(IReadOnlyList<int> RunNos, DateTimeOffset? CheckedAtUtc, string Status);

public sealed record EvidenceManifestFile(
    string Path,
    string Kind,
    long SizeBytes,
    string Sha256,
    string Source,
    string? Usage,
    EvidenceManifestCrl? Crl);

public sealed record EvidenceManifestCrl(
    string Issuer,
    string? Number,
    DateTimeOffset ThisUpdateUtc,
    DateTimeOffset? NextUpdateUtc);

public sealed record EvidenceManifestMissing(string Code, string Description);
