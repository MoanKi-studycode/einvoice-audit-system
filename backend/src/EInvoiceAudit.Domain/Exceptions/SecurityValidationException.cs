namespace EInvoiceAudit.Domain.Exceptions;

public sealed class SecurityValidationException : DomainException
{
    public SecurityValidationException(string errorCode, string message, Exception? innerException = null)
        : base(
            errorCode: errorCode,
            message: message,
            statusCode: 400,
            innerException: innerException)
    {
    }
}
