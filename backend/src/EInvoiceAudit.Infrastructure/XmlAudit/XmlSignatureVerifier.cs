using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text.RegularExpressions;
using System.Xml;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public sealed partial class XmlSignatureVerifier : IXmlSignatureVerifier
{
    public const string MissingInvoiceReferenceErrorCode = "SIGNATURE_MISSING_INVOICE_REFERENCE";
    public const string MultipleInvoiceDataErrorCode = "SIGNATURE_MULTIPLE_INVOICE_DATA";
    public const string MissingCqtSignatureErrorCode = "CQT_SIGNATURE_MISSING_FOR_CODED_INVOICE";
    public const string MissingCashRegisterCodeErrorCode = "CQT_CODE_MISSING_FOR_CASH_REGISTER";
    public const string SigningTimeMissingErrorCode = "SIGNING_TIME_MISSING";
    public const string SigningTimeNotSignedErrorCode = "SIGNING_TIME_NOT_SIGNED";
    public const string SigningTimeAmbiguousErrorCode = "SIGNING_TIME_AMBIGUOUS";
    public const string SigningTimeUnparseableErrorCode = "SIGNING_TIME_UNPARSEABLE";

    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);
    private static readonly string[] LocalDateTimeFormats =
    {
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-ddTHH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF"
    };

    private readonly ICertificateChainValidator _chainValidator;
    private readonly ICqtCertificateValidator _cqtValidator;
    private readonly SignatureVerifierOptions _options;
    private readonly ILogger<XmlSignatureVerifier> _logger;

    public XmlSignatureVerifier(
        ICertificateChainValidator chainValidator,
        ICqtCertificateValidator cqtValidator,
        IOptions<SignatureVerifierOptions> options,
        ILogger<XmlSignatureVerifier> logger)
    {
        _chainValidator = chainValidator;
        _cqtValidator = cqtValidator;
        _options = options.Value;
        _logger = logger;
    }

    [GeneratedRegex(@"(Z|[+-]\d{2}:?\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitOffsetRegex();

    public SignatureVerificationResult Verify(byte[] xmlContent, ParsedInvoice invoice, SignatureVerificationContext context)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        context ??= SignatureVerificationContext.Empty;

        var document = SecureXmlLoader.Load(xmlContent);
        var hdon = XmlNodeHelpers.FindInvoiceRoot(document)
            ?? throw new DomainException("INVALID_INVOICE_XML", "Invoice root element <HDon> was not found.", 400);

        var dlhdon = XmlNodeHelpers.Child(hdon, "DLHDon");
        var dscks = XmlNodeHelpers.Child(hdon, "DSCKS");
        var sellerSignature = XmlNodeHelpers.FindSignature(XmlNodeHelpers.Child(dscks, "NBan"));
        var cqtSignature = XmlNodeHelpers.FindSignature(XmlNodeHelpers.Child(dscks, "CQT"));
        var notes = new List<string>();

        if (sellerSignature is null)
        {
            return new SignatureVerificationResult(
                AuditCheckResult.Fail(AuditCheckCode.SIGNATURE,
                    "Seller digital signature <DSCKS><NBan><Signature> is missing.",
                    AuditDetails.Of(("errorCode", "SELLER_SIGNATURE_MISSING"))),
                AuditCheckResult.Warning(AuditCheckCode.SIGNING_TIME,
                    "SigningTime cannot be evaluated because the seller signature is missing.",
                    AuditDetails.Of(("errorCode", SigningTimeMissingErrorCode))),
                _chainValidator.Validate(null, Array.Empty<X509Certificate2>(), null),
                null, null, notes);
        }

        using var seller = VerifySignatureElement(document, sellerSignature, dlhdon);
        var signingTimeLocation = SignedSigningTimeLocator.Locate(document, sellerSignature);
        var trustedSigningTimeUtc = signingTimeLocation.Coverage == SigningTimeCoverage.Signed
            ? ParseSigningTime(signingTimeLocation.SignedValue)
            : null;

        using var cqt = cqtSignature is not null
            ? VerifySignatureElement(document, cqtSignature, dlhdon)
            : null;

        if (cqt is null)
        {
            if (invoice.IsCashRegisterInvoice)
            {
                notes.Add("CQT_SIGNATURE_NOT_REQUIRED_CASH_REGISTER");
            }
            else if (IsCodedNonCashRegisterInvoice(invoice))
            {
                notes.Add(MissingCqtSignatureErrorCode);
            }
            else
            {
                notes.Add("CQT_SIGNATURE_NOT_PRESENT");
            }
        }
        else if (IsCodedNonCashRegisterInvoice(invoice) && string.IsNullOrWhiteSpace(invoice.Mccqt))
        {
            notes.Add(MissingCqtSignatureErrorCode);
        }

        if (IsCashRegisterInvoiceMissingCode(invoice))
        {
            notes.Add(MissingCashRegisterCodeErrorCode);
        }

        var cqtTrust = cqt is { IsValid: true, Certificate: { } cqtCertificate }
            ? _cqtValidator.Validate(cqtCertificate, cqt.EmbeddedCertificates, trustedSigningTimeUtc)
            : null;
        if (cqtTrust is { Status: not AuditCheckStatus.PASS })
        {
            notes.Add(cqtTrust.Code);
        }

        var signatureCheck = BuildSignatureCheck(invoice, context, seller, cqt, cqtTrust, CountInvoiceDataElements(document), notes);
        var signingTimeCheck = BuildSigningTimeCheck(invoice, signingTimeLocation, trustedSigningTimeUtc, seller.Certificate);
        var caChainCheck = _chainValidator.Validate(seller.Certificate, seller.EmbeddedCertificates, trustedSigningTimeUtc);
        var certificateInfo = seller.Certificate is null ? null : BuildCertificateInfo(seller.Certificate);

        return new SignatureVerificationResult(
            signatureCheck,
            signingTimeCheck,
            caChainCheck,
            trustedSigningTimeUtc,
            certificateInfo,
            notes);
    }

    public static DateTimeOffset? ParseSigningTime(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var value = raw.Trim();
        if (ExplicitOffsetRegex().IsMatch(value) &&
            DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var withOffset))
        {
            return withOffset.ToUniversalTime();
        }

        if (DateTime.TryParseExact(value, LocalDateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), VietnamOffset).ToUniversalTime();
        }

        return null;
    }

    private SignatureElementResult VerifySignatureElement(XmlDocument document, XmlElement signatureElement, XmlElement? dlhdon)
    {
        var certificates = new List<X509Certificate2>();
        try
        {
            var signedXml = new InvoiceSignedXml(document);
            signedXml.LoadXml(signatureElement);
            certificates.AddRange(ExtractCertificates(signedXml.KeyInfo));

            var signer = certificates.FirstOrDefault(c => !IsCertificateAuthority(c)) ?? certificates.FirstOrDefault();

            if (!HasInvoiceDataReference(signedXml, document, dlhdon))
            {
                return new SignatureElementResult(
                    false,
                    signer,
                    certificates,
                    MissingInvoiceReferenceErrorCode,
                    "XML signature <SignedInfo> does not contain a <Reference> covering <DLHDon> (directly, via an ancestor such as <HDon>, or as the enveloped document root).");
            }

            if (signer is null)
            {
                return new SignatureElementResult(false, null, certificates, "SIGNER_CERTIFICATE_MISSING",
                    "No X509Certificate found in <KeyInfo><X509Data>.");
            }

            var isValid = signedXml.CheckSignature(signer, verifySignatureOnly: true);
            return new SignatureElementResult(
                isValid,
                signer,
                certificates,
                isValid ? null : "SIGNATURE_INVALID",
                isValid ? null : "SignedXml.CheckSignature returned false (digest or signature value mismatch).");
        }
        catch (CryptographicException ex)
        {
            _logger.LogWarning(ex, "Malformed XML signature encountered.");
            return new SignatureElementResult(false, certificates.FirstOrDefault(), certificates, "SIGNATURE_MALFORMED", ex.Message);
        }
    }

    private static int CountInvoiceDataElements(XmlDocument document) =>
        document.GetElementsByTagName("*").OfType<XmlElement>().Count(e => e.LocalName == "DLHDon");

    private static bool HasInvoiceDataReference(SignedXml signedXml, XmlDocument document, XmlElement? dlhdon)
    {
        var references = signedXml.SignedInfo?.References;
        if (dlhdon is null || references is null || references.Count == 0)
        {
            return false;
        }

        foreach (var item in references)
        {
            if (item is not Reference reference ||
                reference.Uri is null ||
                !XmlSignatureReferences.UsesOnlyDigestPreservingTransforms(reference))
            {
                continue;
            }

            if (reference.Uri.Length == 0)
            {
                return true;
            }

            if (XmlSignatureReferences.TryGetSameDocumentId(reference.Uri, out var id) &&
                XmlSignatureReferences.FindUniqueElementById(document, id) is { } target &&
                XmlSignatureReferences.IsSelfOrDescendantOf(dlhdon, target))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<X509Certificate2> ExtractCertificates(KeyInfo? keyInfo)
    {
        if (keyInfo is null)
        {
            yield break;
        }

        foreach (var clause in keyInfo)
        {
            if (clause is not KeyInfoX509Data x509Data || x509Data.Certificates is null)
            {
                continue;
            }

            foreach (var item in x509Data.Certificates)
            {
                if (item is X509Certificate2 certificate2)
                {
                    yield return certificate2;
                }
                else if (item is X509Certificate certificate)
                {
                    using (certificate)
                    {
                        yield return new X509Certificate2(certificate);
                    }
                }
            }
        }
    }

    private static bool IsCertificateAuthority(X509Certificate2 certificate) =>
        certificate.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault()?.CertificateAuthority == true;

    private static AuditCheckResult BuildSignatureCheck(
        ParsedInvoice invoice,
        SignatureVerificationContext context,
        SignatureElementResult seller,
        SignatureElementResult? cqt,
        CqtCertificateTrustResult? cqtTrust,
        int invoiceDataCount,
        List<string> notes)
    {
        var details = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["sellerSignature"] = seller.IsValid ? "VALID" : "INVALID",
            ["cqtSignature"] = cqt is null
                ? (invoice.IsCashRegisterInvoice ? "NOT_REQUIRED_CASH_REGISTER" : "NOT_PRESENT")
                : (cqt.IsValid ? "VALID" : "INVALID"),
            ["isCashRegister"] = invoice.IsCashRegisterInvoice ? "true" : "false",
            ["mccqtPresent"] = string.IsNullOrWhiteSpace(invoice.Mccqt) ? "false" : "true",
            ["signerSubject"] = seller.Certificate?.Subject
        };

        if (!seller.IsValid)
        {
            var errorCode = seller.ErrorCode ?? "SIGNATURE_INVALID";
            details["errorCode"] = errorCode;
            details["error"] = seller.ErrorDetail;
            var message = string.Equals(errorCode, MissingInvoiceReferenceErrorCode, StringComparison.Ordinal)
                ? "Seller XML digital signature is INVALID: <SignedInfo> does not reference <DLHDon> (possible XML Signature Wrapping)."
                : "Seller XML digital signature is INVALID: the invoice content or SigningTime was modified after signing.";
            return AuditCheckResult.Fail(AuditCheckCode.SIGNATURE, message, details);
        }

        if (invoiceDataCount > 1)
        {
            details["errorCode"] = MultipleInvoiceDataErrorCode;
            details["invoiceDataCount"] = invoiceDataCount.ToString(CultureInfo.InvariantCulture);
            return AuditCheckResult.Fail(
                AuditCheckCode.SIGNATURE,
                $"The XML contains {invoiceDataCount} <DLHDon> elements but the seller signature covers only one of them (possible XML Signature Wrapping).",
                details);
        }

        if (cqt is { IsValid: false })
        {
            var errorCode = string.Equals(cqt.ErrorCode, MissingInvoiceReferenceErrorCode, StringComparison.Ordinal)
                ? MissingInvoiceReferenceErrorCode
                : "CQT_SIGNATURE_INVALID";
            details["errorCode"] = errorCode;
            details["error"] = cqt.ErrorDetail;
            var message = string.Equals(errorCode, MissingInvoiceReferenceErrorCode, StringComparison.Ordinal)
                ? "Tax authority (CQT) XML digital signature is INVALID: <SignedInfo> does not reference <DLHDon>."
                : "Tax authority (CQT) XML digital signature is INVALID.";
            return AuditCheckResult.Fail(AuditCheckCode.SIGNATURE, message, details);
        }

        if (cqtTrust is not null)
        {
            foreach (var (key, value) in cqtTrust.Details)
            {
                details[key] = value;
            }

            details["cqtCertificateTrust"] = cqtTrust.Code;
        }

        if (cqtTrust is { Status: AuditCheckStatus.FAIL })
        {
            return AuditCheckResult.Fail(AuditCheckCode.SIGNATURE, cqtTrust.Message, WithErrorCode(details, cqtTrust.Code));
        }

        var identity = SellerIdentityMatcher.Match(invoice.Seller.TaxCode, invoice.Seller.Name, seller.Certificate!, context);
        details["identityCode"] = identity.Code;
        details["certificateTaxCode"] = identity.CertificateTaxCode;
        details["certificateCommonName"] = identity.CertificateCommonName;
        if (identity.Note is not null)
        {
            notes.Add(identity.Note);
            details["note"] = identity.Note;
        }

        if (identity.Status == AuditCheckStatus.FAIL)
        {
            return AuditCheckResult.Fail(AuditCheckCode.SIGNATURE, identity.Message,
                WithErrorCode(details, identity.Code));
        }

        if (IsCodedNonCashRegisterInvoice(invoice))
        {
            var missingCqtSignature = cqt is null;
            var missingMccqt = string.IsNullOrWhiteSpace(invoice.Mccqt);
            if (missingCqtSignature && missingMccqt)
            {
                return AuditCheckResult.Fail(
                    AuditCheckCode.SIGNATURE,
                    "Coded e-invoice (KHHDon starts with 'C') is missing both tax authority (CQT) signature <DSCKS><CQT><Signature> and <MCCQT>.",
                    WithErrorCode(details, MissingCqtSignatureErrorCode));
            }

            if (missingCqtSignature || missingMccqt)
            {
                var missingMessage = missingCqtSignature
                    ? "Coded e-invoice (KHHDon starts with 'C') is missing tax authority (CQT) signature <DSCKS><CQT><Signature>."
                    : "Coded e-invoice (KHHDon starts with 'C') is missing tax authority code <MCCQT>.";
                return AuditCheckResult.Warning(
                    AuditCheckCode.SIGNATURE,
                    missingMessage,
                    WithErrorCode(details, MissingCqtSignatureErrorCode));
            }
        }

        if (IsCashRegisterInvoiceMissingCode(invoice))
        {
            return AuditCheckResult.Warning(
                AuditCheckCode.SIGNATURE,
                "Cash-register e-invoice (KHHDon starts with 'C') is missing tax authority code <MCCQT>.",
                WithErrorCode(details, MissingCashRegisterCodeErrorCode));
        }

        if (cqtTrust is { Status: AuditCheckStatus.WARNING })
        {
            return AuditCheckResult.Warning(AuditCheckCode.SIGNATURE, cqtTrust.Message, WithErrorCode(details, cqtTrust.Code));
        }

        return identity.Status switch
        {
            AuditCheckStatus.WARNING => AuditCheckResult.Warning(AuditCheckCode.SIGNATURE, identity.Message,
                WithErrorCode(details, identity.Code)),
            _ => AuditCheckResult.Pass(AuditCheckCode.SIGNATURE,
                cqt is null
                    ? "Seller XML digital signature is valid."
                    : "Seller and tax authority (CQT) XML digital signatures are valid and the CQT certificate chains to a trusted CQT root.",
                details)
        };
    }

    private static bool IsCashRegisterInvoiceMissingCode(ParsedInvoice invoice) =>
        invoice.IsCashRegisterInvoice && HasCodedSerial(invoice) && string.IsNullOrWhiteSpace(invoice.Mccqt);

    private static bool IsCodedNonCashRegisterInvoice(ParsedInvoice invoice) =>
        !invoice.IsCashRegisterInvoice && HasCodedSerial(invoice);

    private static bool HasCodedSerial(ParsedInvoice invoice) =>
        !string.IsNullOrWhiteSpace(invoice.SerialCode) &&
        invoice.SerialCode.StartsWith("C", StringComparison.OrdinalIgnoreCase);

    private AuditCheckResult BuildSigningTimeCheck(
        ParsedInvoice invoice,
        SigningTimeLocation location,
        DateTimeOffset? trustedSigningTimeUtc,
        X509Certificate2? certificate)
    {
        var untrustedLocationCheck = BuildUntrustedSigningTimeCheck(location);
        if (untrustedLocationCheck is not null)
        {
            return untrustedLocationCheck;
        }

        if (trustedSigningTimeUtc is null)
        {
            return AuditCheckResult.Warning(AuditCheckCode.SIGNING_TIME,
                $"Signed SigningTime value '{location.SignedValue}' could not be parsed.",
                WithIgnoredUnsignedSigningTimes(
                    new Dictionary<string, string?>(StringComparer.Ordinal)
                    {
                        ["errorCode"] = SigningTimeUnparseableErrorCode,
                        ["signingTimeCoverage"] = location.Coverage.ToString()
                    },
                    location));
        }

        var signingTime = trustedSigningTimeUtc.Value;
        var localDate = DateOnly.FromDateTime(signingTime.ToOffset(VietnamOffset).DateTime);
        var details = WithIgnoredUnsignedSigningTimes(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["signingTimeUtc"] = signingTime.ToString("O", CultureInfo.InvariantCulture),
                ["signingTimeLocal"] = signingTime.ToOffset(VietnamOffset).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
                ["issueDate"] = invoice.IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["signingTimeCoverage"] = location.Coverage.ToString()
            },
            location);

        if (certificate is null)
        {
            details["errorCode"] = "SIGNER_CERTIFICATE_MISSING";
            return AuditCheckResult.Warning(AuditCheckCode.SIGNING_TIME,
                "SigningTime found but certificate validity cannot be checked (certificate missing).", details);
        }

        var notBefore = new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero);
        var notAfter = new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        details["certNotBeforeUtc"] = notBefore.ToString("O", CultureInfo.InvariantCulture);
        details["certNotAfterUtc"] = notAfter.ToString("O", CultureInfo.InvariantCulture);

        if (signingTime < notBefore || signingTime > notAfter)
        {
            details["errorCode"] = "SIGNING_TIME_OUTSIDE_CERT_VALIDITY";
            return AuditCheckResult.Fail(AuditCheckCode.SIGNING_TIME,
                "Invoice was signed outside the certificate validity period (NotBefore ≤ SigningTime ≤ NotAfter violated).",
                details);
        }

        if (localDate < invoice.IssueDate)
        {
            details["errorCode"] = "SIGNED_BEFORE_ISSUE_DATE";
            return AuditCheckResult.Warning(AuditCheckCode.SIGNING_TIME,
                $"Invoice was signed on {localDate:yyyy-MM-dd}, before its issue date {invoice.IssueDate:yyyy-MM-dd}.",
                details);
        }

        var delayDays = localDate.DayNumber - invoice.IssueDate.DayNumber;
        if (delayDays > _options.MaxSigningDelayDays)
        {
            details["errorCode"] = "SIGNING_DELAYED";
            details["delayDays"] = delayDays.ToString(CultureInfo.InvariantCulture);
            return AuditCheckResult.Warning(AuditCheckCode.SIGNING_TIME,
                $"Invoice was signed {delayDays} day(s) after its issue date (abnormal delay).",
                details);
        }

        return AuditCheckResult.Pass(AuditCheckCode.SIGNING_TIME,
            "SigningTime is within the certificate validity period and consistent with the issue date.",
            details);
    }

    private static AuditCheckResult? BuildUntrustedSigningTimeCheck(SigningTimeLocation location) =>
        location.Coverage switch
        {
            SigningTimeCoverage.Missing => AuditCheckResult.Warning(AuditCheckCode.SIGNING_TIME,
                "SigningTime was not found in the seller signature.",
                AuditDetails.Of(
                    ("errorCode", SigningTimeMissingErrorCode),
                    ("signingTimeCoverage", location.Coverage.ToString()))),
            SigningTimeCoverage.NotSigned => AuditCheckResult.Warning(AuditCheckCode.SIGNING_TIME,
                "SigningTime is present but is not covered by any <Reference> in the seller <SignedInfo>; the unsigned value is untrusted and ignored, and the CA chain is evaluated at the current time.",
                AuditDetails.Of(
                    ("errorCode", SigningTimeNotSignedErrorCode),
                    ("signingTimeCoverage", location.Coverage.ToString()),
                    ("unsignedSigningTime", location.FirstUnsignedValue),
                    ("ignoredUnsignedSigningTimeCount", location.UnsignedCount.ToString(CultureInfo.InvariantCulture)))),
            SigningTimeCoverage.Ambiguous => AuditCheckResult.Warning(AuditCheckCode.SIGNING_TIME,
                "The seller signature covers multiple conflicting SigningTime values; none of them can be trusted.",
                AuditDetails.Of(
                    ("errorCode", SigningTimeAmbiguousErrorCode),
                    ("signingTimeCoverage", location.Coverage.ToString()),
                    ("ignoredUnsignedSigningTimeCount", location.UnsignedCount.ToString(CultureInfo.InvariantCulture)))),
            _ => null
        };

    private static Dictionary<string, string?> WithIgnoredUnsignedSigningTimes(
        Dictionary<string, string?> details,
        SigningTimeLocation location)
    {
        if (location.UnsignedCount > 0)
        {
            details["ignoredUnsignedSigningTimeCount"] = location.UnsignedCount.ToString(CultureInfo.InvariantCulture);
            details["unsignedSigningTime"] = location.FirstUnsignedValue;
        }

        return details;
    }

    private static SignerCertificateInfo BuildCertificateInfo(X509Certificate2 certificate) => new(
        Subject: certificate.Subject,
        Issuer: certificate.Issuer,
        SerialNumber: certificate.SerialNumber,
        Thumbprint: certificate.Thumbprint,
        NotBeforeUtc: new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero),
        NotAfterUtc: new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero),
        CommonName: SellerIdentityMatcher.ExtractCommonName(certificate),
        TaxCodeInCertificate: SellerIdentityMatcher.ExtractTaxCode(certificate));

    private static Dictionary<string, string?> WithErrorCode(Dictionary<string, string?> details, string errorCode)
    {
        details["errorCode"] = errorCode;
        return details;
    }

    private sealed record SignatureElementResult(
        bool IsValid,
        X509Certificate2? Certificate,
        IReadOnlyCollection<X509Certificate2> EmbeddedCertificates,
        string? ErrorCode,
        string? ErrorDetail) : IDisposable
    {
        public void Dispose()
        {
            var disposed = new HashSet<X509Certificate2>(ReferenceEqualityComparer.Instance);
            foreach (var cert in EmbeddedCertificates)
            {
                if (disposed.Add(cert))
                {
                    cert.Dispose();
                }
            }

            if (Certificate is not null && disposed.Add(Certificate))
            {
                Certificate.Dispose();
            }
        }
    }
}
