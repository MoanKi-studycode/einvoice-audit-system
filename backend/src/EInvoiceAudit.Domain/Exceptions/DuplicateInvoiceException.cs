using EInvoiceAudit.Domain.ValueObjects;

namespace EInvoiceAudit.Domain.Exceptions;

public sealed class DuplicateInvoiceException : DomainException
{
    public InvoiceKey InvoiceKey { get; }

    public DuplicateInvoiceException(InvoiceKey invoiceKey, string? message = null, Exception? innerException = null)
        : base(
            errorCode: "DUPLICATE_INVOICE",
            message: message ?? $"Invoice '{invoiceKey.ToCompositeKey()}' already exists.",
            statusCode: 409,
            innerException: innerException)
    {
        InvoiceKey = invoiceKey;
    }
}
