namespace EInvoiceAudit.Application.Common.Models;

public enum TaxCodeLookupOutcome
{
    Found,
    NotFound,
    Unavailable,
    InvalidFormat
}

public sealed record TaxCodeLookupResult(
    TaxCodeLookupOutcome Outcome,
    string TaxCode,
    string? LegalName,
    string? Address,
    bool FromCache,
    string? FailureReason);

public sealed record PartnerTaxCacheEntry(
    string TaxCode,
    string? LegalName,
    string? Address,
    string? RawResponseJson,
    DateTimeOffset FetchedAtUtc);
