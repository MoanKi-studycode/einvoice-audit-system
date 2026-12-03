using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.DTOs;

public sealed record GdtInvoiceRecord(
    string SellerTaxCode,
    string? SellerName,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly? IssueDate,
    decimal TotalBeforeTax,
    decimal TotalVat,
    decimal TotalAmount,
    string? InvoiceStatus,
    string? Mccqt);

public sealed record ReconciliationRunRequest(
    InvoiceDirection Direction,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    string FileName,
    byte[] FileContent);

public sealed record ReconciliationSummaryDto(
    int GdtTotalCount,
    int InternalTotalCount,
    int MatchedCount,
    int MissingInInternalCount,
    int MissingOrMismatchInGdtCount);

public sealed record ReconciliationMatchedItemDto(
    Guid InternalInvoiceId,
    string SellerTaxCode,
    string SellerName,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly IssueDate,
    decimal InternalTotalAmount,
    decimal GdtTotalAmount,
    string AuditStatus);

public sealed record ReconciliationMissingInternalItemDto(
    string SellerTaxCode,
    string? SellerName,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly? IssueDate,
    decimal GdtTotalBeforeTax,
    decimal GdtTotalVat,
    decimal GdtTotalAmount,
    string? GdtStatus,
    string? Mccqt);

public sealed record ReconciliationMismatchItemDto(
    Guid InternalInvoiceId,
    string SellerTaxCode,
    string SellerName,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly IssueDate,
    decimal InternalTotalAmount,
    decimal? GdtTotalAmount,
    string ReasonCode,
    string ReasonMessage,
    string AuditStatus,
    string? GdtStatus = null);

public sealed record ReconciliationRunResponse(
    Guid SessionId,
    string SourceFormat,
    string Direction,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    DateTimeOffset CreatedAt,
    ReconciliationSummaryDto Summary,
    IReadOnlyList<ReconciliationMatchedItemDto> Matched,
    IReadOnlyList<ReconciliationMissingInternalItemDto> MissingInInternal,
    IReadOnlyList<ReconciliationMismatchItemDto> MissingOrMismatchInGdt);

public sealed record ReconciliationSessionListItemDto(
    Guid Id,
    string SourceFormat,
    string Direction,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    ReconciliationSummaryDto Summary,
    DateTimeOffset CreatedAt);
