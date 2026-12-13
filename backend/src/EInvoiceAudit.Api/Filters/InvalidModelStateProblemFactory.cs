using Microsoft.AspNetCore.Mvc;

namespace EInvoiceAudit.Api.Filters;

public static class InvalidModelStateProblemFactory
{
    public const string ErrorCode = "INVALID_REQUEST_FORMAT";
    public const string FieldMessage = "Giá trị không hợp lệ hoặc sai định dạng.";

    public static IActionResult Create(ActionContext context)
    {
        var errors = context.ModelState
            .Where(entry => entry.Value is { Errors.Count: > 0 })
            .GroupBy(entry => NormalizeFieldName(entry.Key))
            .ToDictionary(group => group.Key, _ => new[] { FieldMessage });

        var problem = new
        {
            type = "https://httpstatuses.com/400",
            title = "Bad Request",
            status = StatusCodes.Status400BadRequest,
            detail = "The request body or parameters could not be read.",
            errorCode = ErrorCode,
            errors
        };

        return new ObjectResult(problem)
        {
            StatusCode = StatusCodes.Status400BadRequest,
            ContentTypes = { "application/problem+json" }
        };
    }

    public static string NormalizeFieldName(string key)
    {
        var trimmed = key.StartsWith("$.", StringComparison.Ordinal) ? key[2..] : key.TrimStart('$');
        return string.IsNullOrWhiteSpace(trimmed) ? "request" : trimmed;
    }
}
