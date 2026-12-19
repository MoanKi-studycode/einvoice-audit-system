using System.Security.Cryptography.X509Certificates;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public enum RevocationStatus
{
    Unknown,
    Good,
    Revoked
}

public static class RevocationSources
{
    public const string Crl = "CRL";
    public const string Ocsp = "OCSP";
}

public sealed record RevocationEvidence(
    RevocationStatus Status,
    string? Source,
    string Reason,
    DateTimeOffset? RevocationTimeUtc = null,
    X509RevocationReason? RevocationReason = null,
    DateTimeOffset? EvidenceTimeUtc = null)
{
    public IReadOnlyList<string> CrlSha256 { get; init; } = Array.Empty<string>();

    public RevocationEvidence WithCrls(IEnumerable<string> crlSha256) =>
        this with { CrlSha256 = CrlSha256.Concat(crlSha256).Distinct(StringComparer.Ordinal).ToList() };

    public static RevocationEvidence Unknown(string reason, string? source = null) =>
        new(RevocationStatus.Unknown, source, reason);

    public static RevocationEvidence Good(string source, DateTimeOffset evidenceTimeUtc) =>
        new(RevocationStatus.Good, source, "NOT_REVOKED", EvidenceTimeUtc: evidenceTimeUtc);

    public static RevocationEvidence Revoked(
        string source,
        DateTimeOffset revocationTimeUtc,
        X509RevocationReason? reason,
        DateTimeOffset evidenceTimeUtc) =>
        new(RevocationStatus.Revoked, source, "REVOKED", revocationTimeUtc, reason, evidenceTimeUtc);
}
