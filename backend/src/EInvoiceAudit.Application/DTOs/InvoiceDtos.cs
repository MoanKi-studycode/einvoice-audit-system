using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.DTOs;

public sealed record UploadFileInput(
    string FileName,
    byte[] Content);

public sealed record ProcessedFileItemDto(
    string Filename,
    string Outcome,
    Guid InvoiceId,
    string AuditStatus,
    IReadOnlyList<string> Warnings);

public sealed record SkippedDuplicateItemDto(
    string Filename,
    string Outcome,
    Guid InvoiceId,
    string Sha256Hash);

public sealed record RejectedFileItemDto(
    string Filename,
    string ErrorCode,
    string Reason);

public sealed record BatchUploadResponse(
    int TotalFilesReceived,
    IReadOnlyList<ProcessedFileItemDto> Processed,
    IReadOnlyList<SkippedDuplicateItemDto> SkippedDuplicates,
    IReadOnlyList<RejectedFileItemDto> Rejected);

public sealed record InvoiceListQuery(
    InvoiceDirection? Direction = null,
    AuditStatus? Status = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    string? Search = null,
    int Page = 1,
    int PageSize = 20,
    bool IncludeDeleted = false);

public sealed record InvoiceListItemDto(
    Guid Id,
    string Direction,
    string? InvoiceType,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly IssueDate,
    DateTimeOffset? SigningTime,
    string? Mccqt,
    string? LookupCode,
    string SellerTaxCode,
    string SellerName,
    string? BuyerTaxCode,
    string? BuyerName,
    string CurrencyCode,
    decimal? ExchangeRate,
    decimal TotalBeforeTax,
    decimal TotalDiscount,
    decimal TotalVat,
    decimal TotalAmount,
    decimal? TotalAmountVnd,
    string LifecycleStatus,
    string AuditStatus,
    bool HasXml,
    bool HasPdf,
    DateTimeOffset CreatedAt,
    bool IsDeleted = false,
    string? DeletedReason = null,
    DateTimeOffset? DeletedAt = null);

public sealed record InvoiceListResponse(
    IReadOnlyList<InvoiceListItemDto> Items,
    int TotalCount,
    decimal TotalAmountSum,
    int Page,
    int PageSize,
    int UnconvertedInvoiceCount);

public sealed record InvoiceItemDto(
    Guid Id,
    int LineNo,
    string? ItemCode,
    string ItemName,
    string? Unit,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountAmount,
    string? VatRate,
    decimal VatAmount,
    decimal LineTotal);

public sealed record InvoiceFileDto(
    Guid Id,
    string FileType,
    string OriginalFilename,
    string Sha256Hash,
    long FileSizeBytes,
    Guid UploadedBy,
    DateTimeOffset UploadedAt);

public sealed record AuditCheckDto(
    Guid Id,
    string CheckCode,
    string Status,
    string Message,
    string? DetailsJson,
    DateTimeOffset CheckedAt);

public sealed record AuditHistoryCheckDto(
    Guid Id,
    int RunNo,
    string CheckCode,
    string Status,
    string Message,
    string? DetailsJson,
    DateTimeOffset CheckedAt,
    bool IsCurrent,
    DateTimeOffset? SupersededAt);

public sealed record AuditRunDto(
    int RunNo,
    DateTimeOffset CheckedAt,
    bool ContainsCurrentChecks,
    IReadOnlyList<AuditHistoryCheckDto> Checks);

public sealed record InvoiceAuditHistoryDto(
    Guid InvoiceId,
    IReadOnlyList<AuditRunDto> Runs);

public sealed record InvoiceDetailDto(
    Guid Id,
    Guid CompanyId,
    string Direction,
    string? InvoiceType,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly IssueDate,
    DateTimeOffset? SigningTime,
    string? Mccqt,
    string? LookupCode,
    string SellerTaxCode,
    string SellerName,
    string? SellerAddress,
    string? SellerBankAccount,
    string? BuyerTaxCode,
    string? BuyerName,
    string? BuyerAddress,
    string CurrencyCode,
    decimal? ExchangeRate,
    string? PaymentMethod,
    string PaymentMethodKind,
    decimal TotalBeforeTax,
    decimal TotalDiscount,
    decimal TotalVat,
    decimal TotalAmount,
    decimal? TotalBeforeTaxVnd,
    decimal? TotalDiscountVnd,
    decimal? TotalVatVnd,
    decimal? TotalAmountVnd,
    string LifecycleStatus,
    string? RelatedInvoiceRef,
    string AuditStatus,
    string? LookupPortalHint,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<InvoiceItemDto> Items,
    IReadOnlyList<InvoiceFileDto> Files,
    IReadOnlyList<AuditCheckDto> AuditChecks,
    PaymentConfirmationDto? PaymentConfirmation = null);

public sealed record ManualKeyRequest(
    string SellerTaxCode,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly IssueDate,
    decimal TotalAmount,
    string? SellerName = null,
    string? LookupCode = null);

public sealed record SoftDeleteInvoiceRequest(string Reason);

public sealed record SoftDeleteInvoiceResponse(
    Guid Id,
    bool IsDeleted,
    string DeletedReason,
    DateTimeOffset DeletedAt);

public sealed record RestoreInvoiceResponse(
    Guid Id,
    bool IsDeleted,
    DateTimeOffset RestoredAt);

public sealed record ExportZipRequest(IReadOnlyList<Guid> InvoiceIds);

public sealed record UploadLimitsDto(
    long MaxFileMegabytes,
    long MaxZipUncompressedMegabytes,
    int MaxZipEntries,
    int MaxBatchFiles,
    long MaxBatchUncompressedMegabytes,
    int MaxRequestMegabytes);

public sealed record BinaryFileResponse(
    byte[] Content,
    string ContentType,
    string FileName);
