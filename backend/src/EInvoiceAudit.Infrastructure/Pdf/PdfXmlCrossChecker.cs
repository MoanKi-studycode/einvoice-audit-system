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
            ["xmlMccqt"] = xmlInvoice.Mccqt
        };

        if (mismatches.Count > 0)
        {
            if (mccqtMismatch is not null)
            {
                mismatches.Add(mccqtMismatch);
            }

            details["errorCode"] = TamperMismatchCode;
            details["mismatches"] = string.Join("; ", mismatches);
            return new PdfCrossCheckOutcome(
                AuditCheckResult.Fail(
                    AuditCheckCode.PDF_CROSSCHECK,
                    $"PDF content does not match verified XML ({TamperMismatchCode}): {mismatches[0]}",
                    details),
                RequiresManualReview: false);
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
                "PDF seller tax code, serial, invoice number, and total amount match the verified XML.",
                details),
            RequiresManualReview: false);
    }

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
