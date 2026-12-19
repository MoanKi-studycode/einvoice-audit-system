using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Features.Reconciliation;
using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.TaxRisk;

internal static class GdtCancellationReader
{
    private const string MissingInGdtCode = "MISSING_IN_GDT";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<IReadOnlySet<Guid>> LoadCancelledInvoiceIdsAsync(
        IAppDbContext dbContext,
        TaxRiskScanRequest request,
        CancellationToken cancellationToken)
    {
        IQueryable<ReconciliationSession> sessions = dbContext.ReconciliationSessions
            .AsNoTracking()
            .Where(session => session.CompanyId == request.CompanyId &&
                              session.PeriodFrom <= request.ToDate &&
                              session.PeriodTo >= request.FromDate);
        if (request.Direction is { } direction)
        {
            sessions = sessions.Where(session => session.Direction == direction);
        }

        var details = sessions
            .OrderByDescending(session => session.CreatedDate)
            .ThenByDescending(session => session.Id)
            .Select(session => session.DetailsJson)
            .AsAsyncEnumerable();

        var decided = new HashSet<Guid>();
        var cancelled = new HashSet<Guid>();
        await foreach (var json in details.WithCancellation(cancellationToken))
        {
            if (JsonSerializer.Deserialize<SessionDetails>(json, JsonOptions) is not { } session)
            {
                continue;
            }

            foreach (var item in session.Matched ?? Array.Empty<SessionItem>())
            {
                decided.Add(item.InternalInvoiceId);
            }

            foreach (var item in session.MissingOrMismatchInGdt ?? Array.Empty<SessionItem>())
            {
                if (item.ReasonCode != MissingInGdtCode &&
                    decided.Add(item.InternalInvoiceId) &&
                    item.ReasonCode == ReconciliationService.StatusMismatchGdtCancelledCode)
                {
                    cancelled.Add(item.InternalInvoiceId);
                }
            }
        }

        return cancelled;
    }

    private sealed record SessionDetails(
        IReadOnlyList<SessionItem>? Matched,
        IReadOnlyList<SessionItem>? MissingOrMismatchInGdt);

    private sealed record SessionItem(Guid InternalInvoiceId, string? ReasonCode = null);
}
