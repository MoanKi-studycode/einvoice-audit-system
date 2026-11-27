using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Exceptions;

namespace EInvoiceAudit.Infrastructure.Excel;

/// <summary>
/// Parses a GDT batch ZIP archive containing circular 78 XML e-invoices,
/// reusing <see cref="IFileSecurityGuard"/> (Zip Slip / Zip Bomb protection) and <see cref="IXmlInvoiceParser"/>.
/// </summary>
public sealed class GdtZipXmlParser : IGdtZipXmlParser
{
    private readonly IFileSecurityGuard _fileSecurityGuard;
    private readonly IXmlInvoiceParser _xmlInvoiceParser;

    public GdtZipXmlParser(IFileSecurityGuard fileSecurityGuard, IXmlInvoiceParser xmlInvoiceParser)
    {
        _fileSecurityGuard = fileSecurityGuard;
        _xmlInvoiceParser = xmlInvoiceParser;
    }

    public async Task<IReadOnlyList<GdtInvoiceRecord>> ParseAsync(Stream zipStream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(zipStream);

        var extracted = await _fileSecurityGuard.ExtractZipAsync(zipStream, cancellationToken);
        var xmlFiles = extracted.Files.Where(f => f.Kind == DetectedFileKind.Xml).ToList();

        if (xmlFiles.Count == 0)
        {
            throw new DomainException(
                "EMPTY_GDT_ZIP",
                "The uploaded GDT ZIP archive did not contain any valid XML e-invoice files.",
                400);
        }

        var records = new List<GdtInvoiceRecord>(xmlFiles.Count);
        foreach (var xmlFile in xmlFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var parsed = _xmlInvoiceParser.Parse(xmlFile.Content);
            var sellerTaxCode = TaxCodeNormalizer.Normalize(parsed.Seller.TaxCode) ?? parsed.Seller.TaxCode?.Trim() ?? string.Empty;
            var beforeTax = parsed.Totals.TotalBeforeTax ?? parsed.Items.Sum(i => i.LineTotal ?? 0m);
            var vat = parsed.Totals.TotalVat ?? parsed.Items.Sum(i => i.VatAmount ?? 0m);
            var discount = parsed.Totals.TotalDiscount ?? parsed.Items.Sum(i => i.DiscountAmount ?? 0m);
            var totalAmount = parsed.Totals.TotalAmount ?? (beforeTax - discount + vat);

            records.Add(new GdtInvoiceRecord(
                SellerTaxCode: sellerTaxCode,
                SellerName: parsed.Seller.Name?.Trim(),
                TemplateCode: parsed.TemplateCode.Trim().ToUpperInvariant(),
                SerialCode: parsed.SerialCode.Trim().ToUpperInvariant(),
                InvoiceNumber: parsed.InvoiceNumber.Trim(),
                IssueDate: parsed.IssueDate,
                TotalBeforeTax: beforeTax,
                TotalVat: vat,
                TotalAmount: totalAmount,
                InvoiceStatus: "GDT_XML",
                Mccqt: parsed.Mccqt));
        }

        return records;
    }
}
