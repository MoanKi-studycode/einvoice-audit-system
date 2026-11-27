namespace EInvoiceAudit.Domain.ValueObjects;

public sealed record InvoiceKey
{
    public string SellerTaxCode { get; }
    public string TemplateCode { get; }
    public string SerialCode { get; }
    public string InvoiceNumber { get; }

    public InvoiceKey(string sellerTaxCode, string templateCode, string serialCode, string invoiceNumber)
    {
        if (string.IsNullOrWhiteSpace(sellerTaxCode))
        {
            throw new ArgumentException("Seller tax code cannot be empty.", nameof(sellerTaxCode));
        }

        if (string.IsNullOrWhiteSpace(templateCode))
        {
            throw new ArgumentException("Template code cannot be empty.", nameof(templateCode));
        }

        if (string.IsNullOrWhiteSpace(serialCode))
        {
            throw new ArgumentException("Serial code cannot be empty.", nameof(serialCode));
        }

        if (string.IsNullOrWhiteSpace(invoiceNumber))
        {
            throw new ArgumentException("Invoice number cannot be empty.", nameof(invoiceNumber));
        }

        SellerTaxCode = sellerTaxCode.Trim();
        TemplateCode = templateCode.Trim().ToUpperInvariant();
        SerialCode = serialCode.Trim().ToUpperInvariant();
        InvoiceNumber = invoiceNumber.Trim();
    }

    public string ToCompositeKey() => $"{SellerTaxCode}|{TemplateCode}|{SerialCode}|{InvoiceNumber}";

    public override string ToString() => ToCompositeKey();
}
