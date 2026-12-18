using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.WebUtilities;

namespace EInvoiceAudit.Api.Middlewares;

public static class StatusCodeProblemWriter
{
    private const string NotFoundErrorCode = "NOT_FOUND";
    private const string MethodNotAllowedErrorCode = "METHOD_NOT_ALLOWED";
    private const string UnsupportedMediaTypeErrorCode = "UNSUPPORTED_MEDIA_TYPE";
    private const string InternalServerErrorCode = "INTERNAL_SERVER_ERROR";
    private const string RequestRejectedErrorCode = "REQUEST_REJECTED";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static Task WriteAsync(StatusCodeContext context)
    {
        var response = context.HttpContext.Response;
        var statusCode = response.StatusCode;
        var (errorCode, detail) = Describe(statusCode);
        var title = ReasonPhrases.GetReasonPhrase(statusCode);

        var body = JsonSerializer.Serialize(new
        {
            type = $"https://httpstatuses.com/{statusCode}",
            title = title.Length == 0 ? "Error" : title,
            status = statusCode,
            detail,
            errorCode
        }, JsonOptions);

        response.ContentType = "application/problem+json";
        return response.WriteAsync(body, context.HttpContext.RequestAborted);
    }

    private static (string ErrorCode, string Detail) Describe(int statusCode) => statusCode switch
    {
        StatusCodes.Status404NotFound => (NotFoundErrorCode, "The requested resource was not found."),
        StatusCodes.Status405MethodNotAllowed => (MethodNotAllowedErrorCode, "The HTTP method is not supported by this resource."),
        StatusCodes.Status415UnsupportedMediaType => (UnsupportedMediaTypeErrorCode, "The Content-Type of the request is not supported by this resource."),
        >= 500 => (InternalServerErrorCode, "The server could not complete the request."),
        _ => (RequestRejectedErrorCode, "The request could not be completed.")
    };
}
