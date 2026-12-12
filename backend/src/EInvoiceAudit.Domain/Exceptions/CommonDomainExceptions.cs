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

public sealed class TooManyRequestsDomainException : DomainException
{
    public TooManyRequestsDomainException(string message, string errorCode, int retryAfterSeconds)
        : base(errorCode: errorCode, message: message, statusCode: 429)
    {
        RetryAfterSeconds = Math.Max(1, retryAfterSeconds);
    }

    public int RetryAfterSeconds { get; }
}
