using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Invoices;

internal static class InvoiceLifecycleSynchronizer
{
    private const string ReplacementKind = "REPLACEMENT";
    private const string AdjustmentKind = "ADJUSTMENT";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task SynchronizeAsync(
        IAppDbContext dbContext,
        Invoice changedInvoice,
        CancellationToken cancellationToken)
    {
        await SynchronizeReferencedInvoiceAsync(dbContext, changedInvoice, cancellationToken);

        if (!changedInvoice.Deleted)
        {
            await RefreshLifecycleStatusAsync(dbContext, changedInvoice, cancellationToken);
        }
    }

    public static bool IsAdjustment(string? relatedInvoiceRef) => ParseReference(relatedInvoiceRef)?.Kind == AdjustmentKind;

    private static async Task SynchronizeReferencedInvoiceAsync(
        IAppDbContext dbContext,
        Invoice referencingInvoice,
        CancellationToken cancellationToken)
    {
        var reference = ParseReference(referencingInvoice.RelatedInvoiceRef);
        if (reference is null)
        {
            return;
        }

        var original = await InvoiceAuditPersistenceHelper.FindMatchingActiveInvoiceAsync(
            dbContext,
            referencingInvoice.CompanyId,
            referencingInvoice.SellerTaxCode,
            reference.TemplateCode,
            reference.SerialCode,
            reference.InvoiceNumber,
            lookupCode: null,
            excludeInvoiceId: referencingInvoice.Id,
            cancellationToken: cancellationToken);

        if (original is not null)
        {
            await RefreshLifecycleStatusAsync(dbContext, original, cancellationToken);
        }
    }

    private static async Task RefreshLifecycleStatusAsync(
        IAppDbContext dbContext,
        Invoice invoice,
        CancellationToken cancellationToken)
    {
        if (invoice.LifecycleStatus == LifecycleStatus.CANCELLED)
        {
            return;
        }

        var storedReferences = await dbContext.Invoices
            .AsNoTracking()
            .Where(i => i.CompanyId == invoice.CompanyId &&
                        !i.Deleted &&
                        i.Id != invoice.Id &&
                        i.SellerTaxCode == invoice.SellerTaxCode &&
                        i.RelatedInvoiceRef != null &&
                        i.AuditStatus != AuditStatus.INVALID)
            .Select(i => i.RelatedInvoiceRef)
            .ToListAsync(cancellationToken);

        var kinds = storedReferences
            .Select(ParseReference)
            .OfType<StoredReference>()
            .Where(reference => InvoiceAuditPersistenceHelper.KeysMatch(
                invoice.SellerTaxCode,
                invoice.TemplateCode,
                invoice.SerialCode,
                invoice.InvoiceNumber,
                invoice.SellerTaxCode,
                reference.TemplateCode,
                reference.SerialCode,
                reference.InvoiceNumber))
            .Select(reference => reference.Kind)
            .ToHashSet(StringComparer.Ordinal);

        var status = kinds.Contains(ReplacementKind)
            ? LifecycleStatus.REPLACED
            : kinds.Contains(AdjustmentKind) ? LifecycleStatus.ADJUSTED : LifecycleStatus.ORIGINAL;

        if (invoice.LifecycleStatus != status)
        {
            invoice.LifecycleStatus = status;
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private static StoredReference? ParseReference(string? relatedInvoiceRef)
    {
        if (string.IsNullOrWhiteSpace(relatedInvoiceRef))
        {
            return null;
        }

        var reference = JsonSerializer.Deserialize<StoredReference>(relatedInvoiceRef, JsonOptions);
        return string.IsNullOrWhiteSpace(reference?.SerialCode) || string.IsNullOrWhiteSpace(reference.InvoiceNumber)
            ? null
            : reference;
    }

    private sealed record StoredReference(
        string? Kind,
        string? TemplateCode,
        string SerialCode,
        string InvoiceNumber);
}
