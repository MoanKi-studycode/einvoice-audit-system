using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Common.Interfaces;

public interface IDataMaskingService
{
    bool ShouldMask(UserRole? role, CompanySettings settings);

    string? MaskTaxCode(string? taxCode, bool shouldMask);

    string? MaskBankAccount(string? bankAccount, bool shouldMask);

    string? MaskText(string? text, bool shouldMask);

    string? MaskFreeText(string? text, bool shouldMask);

    string? MaskDetailsJson(string? detailsJson, bool shouldMask);
}
