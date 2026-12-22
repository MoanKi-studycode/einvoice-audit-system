using System.Text.Json;
using EInvoiceAudit.Api.Filters;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Exceptions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EInvoiceAudit.Api.Middlewares;

public sealed class GlobalExceptionMiddleware
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionMiddleware> _logger;
    private readonly IHostEnvironment _environment;

    public GlobalExceptionMiddleware(
        RequestDelegate next,
        ILogger<GlobalExceptionMiddleware> logger,
        IHostEnvironment environment)
    {
        _next = next;
        _logger = logger;
        _environment = environment;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        var (statusCode, title, detail, errorCode, errors) = MapException(exception);

        if (statusCode >= 500)
        {
            _logger.LogError(exception, "Unhandled server exception ({ErrorCode}): {Message}", errorCode, exception.Message);
        }
        else
        {
            _logger.LogWarning("Handled domain/client exception ({StatusCode} {ErrorCode}): {Message}", statusCode, errorCode, exception.Message);
        }

        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/problem+json";
        if (exception is TooManyRequestsDomainException tooManyRequests)
        {
            context.Response.Headers.RetryAfter = tooManyRequests.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var payload = new ProblemDetailsResponse(
            Type: $"https://httpstatuses.com/{statusCode}",
            Title: title,
            Status: statusCode,
            Detail: detail,
            ErrorCode: errorCode,
            Errors: errors);

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        await context.Response.WriteAsync(json);
    }

    private (int StatusCode, string Title, string Detail, string ErrorCode, IDictionary<string, string[]>? Errors)
        MapException(Exception exception)
    {
        return exception switch
        {
            DomainException domainEx => (
                domainEx.StatusCode,
                GetTitle(domainEx.StatusCode),
                domainEx.Message,
                domainEx.ErrorCode,
                domainEx.Errors),

            ValidationException validationEx => (
                StatusCodes.Status400BadRequest,
                "Bad Request",
                "One or more validation errors occurred.",
                "VALIDATION_ERROR",
                validationEx.Errors
                    .GroupBy(e => e.PropertyName)
                    .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray())),

            DbUpdateException dbEx when dbEx.InnerException is PostgresException pgEx &&
                                        pgEx.SqlState == PostgresErrorCodes.UniqueViolation =>
                MapUniqueViolation(pgEx),

            PostgresException { SqlState: PostgresErrorCodes.CharacterNotInRepertoire or PostgresErrorCodes.UntranslatableCharacter } or
            DbUpdateException
            {
                InnerException: PostgresException
                {
                    SqlState: PostgresErrorCodes.CharacterNotInRepertoire or PostgresErrorCodes.UntranslatableCharacter
                }
            } => (
                StatusCodes.Status400BadRequest,
                "Bad Request",
                "The request contains characters that cannot be processed.",
                InvalidModelStateProblemFactory.ErrorCode,
                null),

            BadHttpRequestException badRequest when badRequest.StatusCode == StatusCodes.Status413PayloadTooLarge => (
                StatusCodes.Status413PayloadTooLarge,
                "Payload Too Large",
                $"The request exceeds the maximum upload size of {UploadRequestLimits.MaxRequestMegabytes} MB per request.",
                UploadRequestLimits.PayloadTooLargeErrorCode,
                null),

            UnauthorizedAccessException => (
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                "Authentication is required to access this resource.",
                "UNAUTHORIZED",
                null),

            _ => (
                StatusCodes.Status500InternalServerError,
                "Internal Server Error",
                _environment.IsDevelopment()
                    ? exception.Message
                    : "An unexpected error occurred. Please contact support.",
                "INTERNAL_SERVER_ERROR",
                null)
        };
    }

    private static (int, string, string, string, IDictionary<string, string[]>?) MapUniqueViolation(PostgresException pgEx)
    {
        return pgEx.ConstraintName switch
        {
            "ux_invoices_unique_active" => (
                StatusCodes.Status409Conflict,
                "Conflict",
                "An active invoice with the same seller tax code, template, serial, and invoice number already exists.",
                "DUPLICATE_INVOICE",
                null),

            "ux_invoice_files_invoice_object_key" => (
                StatusCodes.Status409Conflict,
                "Conflict",
                "This file is already attached to the invoice.",
                "DUPLICATE_INVOICE_FILE",
                null),

            "ux_audit_checks_invoice_check_code_active" => (
                StatusCodes.Status409Conflict,
                "Conflict",
                "Another verification run for this invoice was saved at the same time. Reload the invoice and retry if needed.",
                "AUDIT_RUN_CONFLICT",
                null),

            "ux_invoice_payment_confirmations_active" => (
                StatusCodes.Status409Conflict,
                "Conflict",
                "Another payment confirmation for this invoice was saved at the same time. Reload and retry if needed.",
                "PAYMENT_CONFIRMATION_CONFLICT",
                null),

            "ux_users_email" => (
                StatusCodes.Status409Conflict,
                "Conflict",
                "A user with this email address already exists.",
                "DUPLICATE_EMAIL",
                null),

            _ => (
                StatusCodes.Status409Conflict,
                "Conflict",
                "A record with the same unique key already exists.",
                "UNIQUE_CONSTRAINT_VIOLATION",
                null)
        };
    }

    private static string GetTitle(int statusCode) => statusCode switch
    {
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        409 => "Conflict",
        413 => "Payload Too Large",
        422 => "Unprocessable Entity",
        429 => "Too Many Requests",
        _ => "Error"
    };

    private sealed record ProblemDetailsResponse(
        string Type,
        string Title,
        int Status,
        string Detail,
        string ErrorCode,
        IDictionary<string, string[]>? Errors);
}
