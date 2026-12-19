using System.Globalization;
using System.Text.Json;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Invoices;

public static class TrustedSigningTime
{
    private const string SignedCoverage = "Signed";

    public static async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> LoadFromAuditChecksAsync(
        IAppDbContext dbContext,
        IReadOnlyCollection<Guid> invoiceIds,
        CancellationToken cancellationToken)
    {
        if (invoiceIds.Count == 0)
        {
            return new Dictionary<Guid, DateTimeOffset>();
        }

        var checks = await dbContext.AuditChecks
            .AsNoTracking()
            .Where(check => invoiceIds.Contains(check.InvoiceId) &&
                            check.CheckCode == AuditCheckCode.SIGNING_TIME &&
                            check.DetailsJson != null)
            .Select(check => new { check.InvoiceId, check.RunNo, check.DetailsJson })
            .ToListAsync(cancellationToken);

        var resolved = new Dictionary<Guid, DateTimeOffset>();
        foreach (var group in checks.GroupBy(check => check.InvoiceId))
        {
            if (FromDetails(group.MaxBy(check => check.RunNo)!.DetailsJson) is { } signingTime)
            {
                resolved[group.Key] = signingTime;
            }
        }

        return resolved;
    }

    public static DateTimeOffset? FromDetails(string? detailsJson)
    {
        if (string.IsNullOrWhiteSpace(detailsJson))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(detailsJson);
            return ReadString(document.RootElement, "signingTimeCoverage") == SignedCoverage &&
                   DateTimeOffset.TryParse(
                       ReadString(document.RootElement, "signingTimeUtc"),
                       CultureInfo.InvariantCulture,
                       DateTimeStyles.AssumeUniversal,
                       out var signingTime)
                ? signingTime.ToUniversalTime()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
