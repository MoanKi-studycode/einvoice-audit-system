namespace EInvoiceAudit.Application.Common.Models;

public static class AuditDetails
{
    public static IReadOnlyDictionary<string, string?> Of(params (string Key, string? Value)[] pairs)
    {
        var dict = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            dict[key] = value;
        }

        return dict;
    }
}
