namespace EInvoiceAudit.Application.Common.Models;

public sealed record CrlSnapshot(
    byte[] Content,
    string Issuer,
    string? CrlNumber,
    DateTimeOffset ThisUpdateUtc,
    DateTimeOffset? NextUpdateUtc,
    bool CoversSigner);

public sealed record EvidenceReport(
    string Title,
    string Subtitle,
    string Footer,
    IReadOnlyList<EvidenceReportSection> Sections);

public sealed record EvidenceReportSection(
    string Heading,
    IReadOnlyList<EvidenceReportField> Fields,
    EvidenceReportTable? Table,
    IReadOnlyList<string> Notes);

public sealed record EvidenceReportField(string Label, string Value);

public sealed record EvidenceReportTable(
    IReadOnlyList<string> Headers,
    IReadOnlyList<double> ColumnWeights,
    IReadOnlyList<IReadOnlyList<string>> Rows);
