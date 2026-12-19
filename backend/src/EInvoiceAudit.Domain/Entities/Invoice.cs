using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.ValueObjects;

namespace EInvoiceAudit.Domain.Entities;

public class Invoice : AuditableEntity
{
    public const int PaymentMethodMaxLength = 100;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public InvoiceDirection Direction { get; set; }
    public string? InvoiceType { get; set; }
    public string TemplateCode { get; set; } = string.Empty;
    public string SerialCode { get; set; } = string.Empty;
    public string InvoiceNumber { get; set; } = string.Empty;
    public DateOnly IssueDate { get; set; }
    public DateTimeOffset? SigningTime { get; set; }
    public string? PaymentMethod { get; set; }
    public string? Mccqt { get; set; }
    public string? LookupCode { get; set; }
    public string SellerTaxCode { get; set; } = string.Empty;
    public string SellerName { get; set; } = string.Empty;
    public string? SellerAddress { get; set; }
    public string? SellerBankAccount { get; set; }
    public string? BuyerTaxCode { get; set; }
    public string? BuyerName { get; set; }
    public string? BuyerAddress { get; set; }
    public string CurrencyCode { get; set; } = "VND";
    public decimal? ExchangeRate { get; set; } = 1.0000m;
    public decimal TotalBeforeTax { get; set; }
    public decimal TotalDiscount { get; set; }
    public decimal TotalVat { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal? TotalBeforeTaxVnd { get; set; }
    public decimal? TotalDiscountVnd { get; set; }
    public decimal? TotalVatVnd { get; set; }
    public decimal? TotalAmountVnd { get; set; }
    public LifecycleStatus LifecycleStatus { get; set; } = LifecycleStatus.ORIGINAL;
    public string? RelatedInvoiceRef { get; set; }
    public AuditStatus AuditStatus { get; set; }
    public string? DeletedReason { get; set; }
    public Guid? DeletedBy { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public string SearchText { get; private set; } = string.Empty;

    public Company Company { get; set; } = null!;
    public User? DeletedByUser { get; set; }
    public ICollection<InvoiceItem> Items { get; set; } = new List<InvoiceItem>();
    public ICollection<InvoiceFile> Files { get; set; } = new List<InvoiceFile>();
    public ICollection<AuditCheck> AuditChecks { get; set; } = new List<AuditCheck>();

    public IEnumerable<InvoiceItem> ActiveItems => Items.Where(item => !item.Deleted);
    public IEnumerable<InvoiceFile> ActiveFiles => Files.Where(file => !file.Deleted);
    public IEnumerable<AuditCheck> ActiveAuditChecks => AuditChecks.Where(check => !check.Deleted);

    public bool HasVndConversion => TotalAmountVnd.HasValue;

    public void RecalculateVndTotals()
    {
        CurrencyCode = VndCurrencyConverter.NormalizeCurrencyCode(CurrencyCode);
        TotalBeforeTaxVnd = VndCurrencyConverter.ToVnd(TotalBeforeTax, CurrencyCode, ExchangeRate);
        TotalDiscountVnd = VndCurrencyConverter.ToVnd(TotalDiscount, CurrencyCode, ExchangeRate);
        TotalVatVnd = VndCurrencyConverter.ToVnd(TotalVat, CurrencyCode, ExchangeRate);
        TotalAmountVnd = VndCurrencyConverter.ToVnd(TotalAmount, CurrencyCode, ExchangeRate);
    }

    public InvoiceKey GetInvoiceKey() => new(SellerTaxCode, TemplateCode, SerialCode, InvoiceNumber);
}
