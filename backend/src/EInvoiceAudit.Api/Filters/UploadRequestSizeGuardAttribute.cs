using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc.Filters;

namespace EInvoiceAudit.Api.Filters;

[AttributeUsage(AttributeTargets.Method)]
public sealed class UploadRequestSizeGuardAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        var contentLength = context.HttpContext.Request.ContentLength;
        if (contentLength > UploadRequestLimits.MaxRequestBytes)
        {
            throw PayloadTooLarge();
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }

    public static DomainException PayloadTooLarge() => new(
        UploadRequestLimits.PayloadTooLargeErrorCode,
        $"The request exceeds the maximum upload size of {UploadRequestLimits.MaxRequestMegabytes} MB per request.",
        StatusCodes.Status413PayloadTooLarge);
}
