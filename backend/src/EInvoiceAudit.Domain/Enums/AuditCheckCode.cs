namespace EInvoiceAudit.Domain.Enums;

public enum AuditCheckCode
{
    SIGNATURE,
    SIGNING_TIME,
    CA_CHAIN,
    MATH,
    TAX_CODE,
    PDF_CROSSCHECK
}
