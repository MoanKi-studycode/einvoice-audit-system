namespace EInvoiceAudit.Domain.Exceptions;

public sealed class NotFoundException : DomainException
{
    public NotFoundException(string message, string errorCode = "NOT_FOUND")
        : base(errorCode: errorCode, message: message, statusCode: 404)
    {
    }
}

public sealed class UnauthorizedDomainException : DomainException
{
    public UnauthorizedDomainException(string message, string errorCode = "UNAUTHORIZED")
        : base(errorCode: errorCode, message: message, statusCode: 401)
    {
    }
}

public sealed class ForbiddenDomainException : DomainException
{
    public ForbiddenDomainException(string message, string errorCode = "FORBIDDEN")
        : base(errorCode: errorCode, message: message, statusCode: 403)
    {
    }
}
