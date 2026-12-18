using System.Globalization;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Infrastructure.Pdf;

public sealed class PdfXmlCrossChecker : IPdfXmlCrossChecker
{
    public const string TamperMismatchCode = "PDF_XML_TAMPER_MISMATCH";
    public const string MccqtMismatchCode = "PDF_MCCQT_MISMATCH";
    public const string ContentMismatchCode = "PDF_CONTENT_MISMATCH";

    private const decimal QuantityTolerance = 0.01m;
    private const decimal MinimumItemAmountTolerance = 1m;

    public AuditStatus DetermineStandaloneStatus(PdfExtractionResult pdf)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        return pdf.HasExtractableText && pdf.HasPairingKey
            ? AuditStatus.PENDING_XML
            : AuditStatus.MANUAL_REVIEW;
    }

    public PdfCrossCheckOutcome CrossCheck(PdfExtractionResult pdf, ParsedInvoice xmlInvoice, decimal roundingTolerance)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        ArgumentNullException.ThrowIfNull(xmlInvoice);

        var tolerance = Math.Max(0m, roundingTolerance);

        if (!pdf.HasExtractableText)
        {
            return new PdfCrossCheckOutcome(
                AuditCheckResult.Warning(
                    AuditCheckCode.PDF_CROSSCHECK,
                    "PDF appears to be a scanned/image-only file with no extractable text. Manual review required.",
                    AuditDetails.Of(("errorCode", "PDF_SCANNED_MANUAL_REVIEW"))),
                RequiresManualReview: true);
        }

        var mismatches = new List<string>();
        var missingFields = new List<string>();

        if (pdf.TotalAmount is { } pdfTotal && xmlInvoice.Totals.TotalAmount is { } xmlTotal)
        {
            if (Math.Abs(pdfTotal - xmlTotal) > tolerance)
            {
                mismatches.Add(string.Create(CultureInfo.InvariantCulture,
                    $"TOTAL_AMOUNT_MISMATCH: PDF={pdfTotal:0.##} vs XML={xmlTotal:0.##}"));
            }
        }
        else if (pdf.TotalAmount is null)
        {
            missingFields.Add("total_amount");
        }

        if (!string.IsNullOrWhiteSpace(pdf.InvoiceNumber))
        {
            if (!InvoiceNumbersMatch(pdf.InvoiceNumber, xmlInvoice.InvoiceNumber))
            {
                mismatches.Add($"INVOICE_NUMBER_MISMATCH: PDF={pdf.InvoiceNumber} vs XML={xmlInvoice.InvoiceNumber}");
            }
        }
        else
        {
            missingFields.Add("invoice_number");
        }

        if (!string.IsNullOrWhiteSpace(pdf.SellerTaxCode) && !string.IsNullOrWhiteSpace(xmlInvoice.Seller.TaxCode))
        {
            if (!TaxCodeNormalizer.AreEquivalent(pdf.SellerTaxCode, xmlInvoice.Seller.TaxCode, allowBranchMatch: false))
            {
                mismatches.Add($"SELLER_TAX_CODE_MISMATCH: PDF={pdf.SellerTaxCode} vs XML={xmlInvoice.Seller.TaxCode}");
            }
        }
        else if (string.IsNullOrWhiteSpace(pdf.SellerTaxCode))
        {
            missingFields.Add("seller_tax_code");
        }

        if (!string.IsNullOrWhiteSpace(pdf.SerialCode))
        {
            if (!SerialCodesMatch(pdf.SerialCode, xmlInvoice.TemplateCode, xmlInvoice.SerialCode))
            {
                mismatches.Add($"SERIAL_CODE_MISMATCH: PDF={pdf.SerialCode} vs XML={xmlInvoice.SerialCode}");
            }
        }
        else
        {
            missingFields.Add("serial_code");
        }

        var mccqtMismatch = !string.IsNullOrWhiteSpace(pdf.Mccqt) && !MccqtMatch(pdf.Mccqt, xmlInvoice.Mccqt)
            ? $"MCCQT_MISMATCH: PDF={pdf.Mccqt} vs XML={(string.IsNullOrWhiteSpace(xmlInvoice.Mccqt) ? "-" : xmlInvoice.Mccqt)}"
            : null;

        var comparedFields = new List<string> { "seller_tax_code", "serial_code", "invoice_number", "total_amount" };
        comparedFields.RemoveAll(missingFields.Contains);
        var contentMismatches = new List<string>();
        CompareBuyer(pdf.Buyer, xmlInvoice.Buyer, comparedFields, contentMismatches);
        CompareLineItems(pdf.LineItems, xmlInvoice, Math.Max(MinimumItemAmountTolerance, tolerance), comparedFields, contentMismatches);

        var details = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["pdfSellerTaxCode"] = pdf.SellerTaxCode,
            ["xmlSellerTaxCode"] = xmlInvoice.Seller.TaxCode,
            ["pdfSerialCode"] = pdf.SerialCode,
            ["xmlSerialCode"] = xmlInvoice.SerialCode,
            ["pdfInvoiceNumber"] = pdf.InvoiceNumber,
            ["xmlInvoiceNumber"] = xmlInvoice.InvoiceNumber,
            ["pdfTotalAmount"] = pdf.TotalAmount?.ToString("0.##", CultureInfo.InvariantCulture),
            ["xmlTotalAmount"] = xmlInvoice.Totals.TotalAmount?.ToString("0.##", CultureInfo.InvariantCulture),
            ["pdfMccqt"] = pdf.Mccqt,
            ["xmlMccqt"] = xmlInvoice.Mccqt,
            ["pdfBuyerTaxCode"] = pdf.Buyer?.TaxCode,
            ["xmlBuyerTaxCode"] = xmlInvoice.Buyer.TaxCode,
            ["comparedFields"] = string.Join(", ", comparedFields)
        };

        if (mismatches.Count > 0)
        {
            if (mccqtMismatch is not null)
            {
                mismatches.Add(mccqtMismatch);
            }

            mismatches.AddRange(contentMismatches);
            details["errorCode"] = TamperMismatchCode;
            details["mismatches"] = string.Join("; ", mismatches);
            return new PdfCrossCheckOutcome(
                AuditCheckResult.Fail(
                    AuditCheckCode.PDF_CROSSCHECK,
                    $"PDF content does not match verified XML ({TamperMismatchCode}): {mismatches[0]}",
                    details),
                RequiresManualReview: false);
        }

        if (contentMismatches.Count > 0)
        {
            if (mccqtMismatch is not null)
            {
                contentMismatches.Add(mccqtMismatch);
            }

            details["errorCode"] = ContentMismatchCode;
            details["mismatches"] = string.Join("; ", contentMismatches);
            if (missingFields.Count > 0)
            {
                details["missingFields"] = string.Join(", ", missingFields);
            }

            return new PdfCrossCheckOutcome(
                AuditCheckResult.Warning(
                    AuditCheckCode.PDF_CROSSCHECK,
                    $"Buyer or line items on the PDF do not match the XML ({ContentMismatchCode}): {contentMismatches[0]}",
                    details),
                RequiresManualReview: missingFields.Count >= 3);
        }

        if (mccqtMismatch is not null)
        {
            details["errorCode"] = MccqtMismatchCode;
            details["mismatches"] = mccqtMismatch;
            if (missingFields.Count > 0)
            {
                details["missingFields"] = string.Join(", ", missingFields);
            }

            return new PdfCrossCheckOutcome(
                AuditCheckResult.Warning(
                    AuditCheckCode.PDF_CROSSCHECK,
                    $"Tax authority code on the PDF does not match the XML ({MccqtMismatchCode}): {mccqtMismatch}",
                    details),
                RequiresManualReview: missingFields.Count >= 3);
        }

        if (missingFields.Count > 0)
        {
            details["errorCode"] = "PDF_PARTIAL_EXTRACTION";
            details["missingFields"] = string.Join(", ", missingFields);
            return new PdfCrossCheckOutcome(
                AuditCheckResult.Warning(
                    AuditCheckCode.PDF_CROSSCHECK,
                    $"Some fields could not be extracted from PDF ({string.Join(", ", missingFields)}); matched extracted fields agree with XML.",
                    details),
                RequiresManualReview: missingFields.Count >= 3);
        }

        return new PdfCrossCheckOutcome(
            AuditCheckResult.Pass(
                AuditCheckCode.PDF_CROSSCHECK,
                $"PDF text matches the verified XML for: {string.Join(", ", comparedFields)}.",
                details),
            RequiresManualReview: false);
    }

    private static void CompareBuyer(
        PdfBuyerBlock? pdfBuyer,
        ParsedParty xmlBuyer,
        List<string> comparedFields,
        List<string> mismatches)
    {
        if (pdfBuyer is null)
        {
            return;
        }

        if (pdfBuyer.TaxCode is { } pdfTaxCode)
        {
            comparedFields.Add("buyer_tax_code");
            var bothBlank = string.IsNullOrWhiteSpace(pdfTaxCode) && string.IsNullOrWhiteSpace(xmlBuyer.TaxCode);
            if (!bothBlank && !TaxCodeNormalizer.AreEquivalent(pdfTaxCode, xmlBuyer.TaxCode, allowBranchMatch: false))
            {
                mismatches.Add($"BUYER_TAX_CODE_MISMATCH: PDF={Display(pdfTaxCode)} vs XML={Display(xmlBuyer.TaxCode)}");
            }
        }

        comparedFields.Add("buyer_name");
        var xmlNames = new[] { xmlBuyer.Name, xmlBuyer.ContactName }.Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
        var pdfKeys = pdfBuyer.Names.Select(NameKey).ToHashSet(StringComparer.Ordinal);
        if (!pdfKeys.SetEquals(xmlNames.Select(NameKey)))
        {
            mismatches.Add(
                $"BUYER_NAME_MISMATCH: PDF={Display(string.Join(" / ", pdfBuyer.Names))} vs XML={Display(string.Join(" / ", xmlNames.Distinct()))}");
        }
    }

    private static void CompareLineItems(
        IReadOnlyList<PdfLineItem>? pdfItems,
        ParsedInvoice xmlInvoice,
        decimal tolerance,
        List<string> comparedFields,
        List<string> mismatches)
    {
        var xmlItems = xmlInvoice.Items
            .Where(item => item is { Quantity: not null, UnitPrice: not null, LineTotal: not null })
            .ToList();
        if (pdfItems is null || xmlItems.Count == 0)
        {
            return;
        }

        comparedFields.Add("line_items");
        var remaining = pdfItems.ToList();
        var unmatchedLines = new List<int>();
        foreach (var xmlItem in xmlItems)
        {
            var index = remaining.FindIndex(pdfItem =>
                Math.Abs(pdfItem.Quantity - xmlItem.Quantity!.Value) <= QuantityTolerance &&
                Math.Abs(pdfItem.UnitPrice - xmlItem.UnitPrice!.Value) <= tolerance &&
                Math.Abs(pdfItem.LineTotal - xmlItem.LineTotal!.Value) <= tolerance);
            if (index < 0)
            {
                unmatchedLines.Add(xmlItem.LineNo);
            }
            else
            {
                remaining.RemoveAt(index);
            }
        }

        if (unmatchedLines.Count > 0)
        {
            mismatches.Add($"LINE_ITEMS_MISMATCH: LINES={string.Join(',', unmatchedLines)}");
        }
        else if (remaining.Count > 0)
        {
            mismatches.Add(string.Create(CultureInfo.InvariantCulture, $"LINE_ITEMS_EXTRA: COUNT={remaining.Count}"));
        }
    }

    private static string NameKey(string? name) =>
        VietnameseTextNormalizer.NormalizeName(name).Replace(" ", string.Empty);

    private static string Display(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "-" : value.Trim().Replace(';', ',');

    private static bool InvoiceNumbersMatch(string pdfNumber, string xmlNumber)
    {
        var a = pdfNumber.Trim().TrimStart('0');
        var b = xmlNumber.Trim().TrimStart('0');
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MccqtMatch(string pdfMccqt, string? xmlMccqt) =>
        string.Equals(NormalizeMccqt(pdfMccqt), NormalizeMccqt(xmlMccqt), StringComparison.Ordinal);

    private static string NormalizeMccqt(string? mccqt) =>
        string.Concat((mccqt ?? string.Empty).Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private static bool SerialCodesMatch(string pdfSerial, string xmlTemplate, string xmlSerial)
    {
        var normalizedPdf = pdfSerial.Trim().ToUpperInvariant();
        var normalizedXmlSerial = xmlSerial.Trim().ToUpperInvariant();
        var combinedXml = $"{xmlTemplate.Trim().ToUpperInvariant()}{normalizedXmlSerial}";

        return string.Equals(normalizedPdf, normalizedXmlSerial, StringComparison.Ordinal) ||
               string.Equals(normalizedPdf, combinedXml, StringComparison.Ordinal);
    }
}
