using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Infrastructure.Security;

/// <summary>
/// Masks personal 12-digit CCCD/tax codes and bank account numbers for non-privileged roles
/// (PRD UC-17 &amp; AGENTS.md Section 4.5).
/// </summary>
public sealed class DataMaskingService : IDataMaskingService
{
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

        // Only mask personal 12-digit CCCD / household personal tax codes; 10-digit corporate tax codes stay readable.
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
}
