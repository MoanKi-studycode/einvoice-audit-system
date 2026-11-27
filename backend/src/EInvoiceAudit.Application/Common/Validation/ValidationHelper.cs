using EInvoiceAudit.Domain.Exceptions;
using FluentValidation;

namespace EInvoiceAudit.Application.Common.Validation;

public static class ValidationHelper
{
    public static async Task ValidateAndThrowDomainAsync<T>(
        IValidator<T> validator,
        T instance,
        CancellationToken cancellationToken = default)
    {
        var result = await validator.ValidateAsync(instance, cancellationToken);
        if (!result.IsValid)
        {
            var errors = result.Errors
                .GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());

            throw new DomainException(
                errorCode: "VALIDATION_ERROR",
                message: "One or more validation errors occurred.",
                statusCode: 400,
                errors: errors);
        }
    }
}
