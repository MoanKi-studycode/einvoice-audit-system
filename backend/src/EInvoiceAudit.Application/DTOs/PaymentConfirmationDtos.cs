using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.DTOs;

public sealed record UpdatePaymentConfirmationsRequest(
    IReadOnlyList<Guid>? InvoiceIds,
    PaymentConfirmationStatus? Status,
    string? Reference,
    DateOnly? PaymentDate,
    string? Note);

public sealed record UpdatePaymentConfirmationsResponse(
    IReadOnlyList<Guid> InvoiceIds,
    string Status,
    int ChangedCount);

public sealed record PaymentConfirmationDto(
    string Status,
    string? Reference,
    DateOnly? PaymentDate,
    string? Note,
    Guid? ConfirmedBy,
    string? ConfirmedByName,
    DateTimeOffset? ConfirmedAt)
{
    public static PaymentConfirmationDto Unverified { get; } =
        new(nameof(PaymentConfirmationStatus.UNVERIFIED), null, null, null, null, null, null);
}
