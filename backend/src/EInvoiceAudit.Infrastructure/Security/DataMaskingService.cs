using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Infrastructure.Security;

public sealed partial class DataMaskingService : IDataMaskingService
{
    private const string AmountKeyMarker = "total";

    [GeneratedRegex(@"(?<![0-9A-Za-z])\d{12}(?![0-9A-Za-z])(?!\.\d)", RegexOptions.CultureInvariant)]
    private static partial Regex PersonalTaxCodeRegex();

    [GeneratedRegex(@"(?<!\d)\d{8,}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex LongDigitRunRegex();

    public bool ShouldMask(UserRole? role, CompanySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return role == UserRole.OWNER && settings.MaskSensitiveFieldsForOwner;
    }

    public string? MaskTaxCode(string? taxCode, bool shouldMask)
    {
        if (!shouldMask || string.IsNullOrWhiteSpace(taxCode))
        {
            return taxCode;
        }

        var normalized = TaxCodeNormalizer.Normalize(taxCode);
        if (normalized is null)
        {
            return taxCode;
        }

        if (TaxCodeNormalizer.DigitLength(normalized) != 12)
        {
            return taxCode;
        }

        return $"{normalized[..3]}******{normalized[^3..]}";
    }

    public string? MaskBankAccount(string? bankAccount, bool shouldMask)
    {
        if (!shouldMask || string.IsNullOrWhiteSpace(bankAccount))
        {
            return bankAccount;
        }

        var trimmed = bankAccount.Trim();
        if (trimmed.Length <= 4)
        {
            return new string('*', trimmed.Length);
        }

        return $"{new string('*', trimmed.Length - 4)}{trimmed[^4..]}";
    }

    public string? MaskText(string? text, bool shouldMask) =>
        !shouldMask || string.IsNullOrEmpty(text)
            ? text
            : PersonalTaxCodeRegex().Replace(text, match => MaskTaxCode(match.Value, true)!);

    public string? MaskFreeText(string? text, bool shouldMask) =>
        !shouldMask || string.IsNullOrEmpty(text)
            ? text
            : LongDigitRunRegex().Replace(text, match => MaskBankAccount(match.Value, true)!);

    public string? MaskDetailsJson(string? detailsJson, bool shouldMask)
    {
        if (!shouldMask || string.IsNullOrWhiteSpace(detailsJson))
        {
            return detailsJson;
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(detailsJson);
        }
        catch (JsonException)
        {
            return MaskText(detailsJson, true);
        }

        if (root is not JsonObject details)
        {
            return MaskText(detailsJson, true);
        }

        foreach (var (key, value) in details.ToList())
        {
            if (!key.Contains(AmountKeyMarker, StringComparison.OrdinalIgnoreCase) &&
                value?.GetValueKind() == JsonValueKind.String)
            {
                details[key] = MaskText(value.GetValue<string>(), true);
            }
        }

        return details.ToJsonString();
    }
}
