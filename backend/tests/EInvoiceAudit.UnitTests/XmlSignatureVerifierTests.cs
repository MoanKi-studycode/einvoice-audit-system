using System.Security.Cryptography.X509Certificates;
using System.Text;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.UnitTests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public class XmlSignatureVerifierTests
{
    private readonly XmlInvoiceParser _parser = new();

    private static XmlSignatureVerifier CreateVerifier(
        IReadOnlyList<X509Certificate2>? trustedRoots = null,
        X509RevocationMode revocationMode = X509RevocationMode.NoCheck)
    {
        var options = Options.Create(new SignatureVerifierOptions
        {
            VnCaCertsPath = Path.Combine(Path.GetTempPath(), "non-existent-vn-ca-" + Guid.NewGuid().ToString("N")),
            RevocationMode = revocationMode,
            DisableCertificateDownloads = true
        });
        var store = new InMemoryTrustedCaStore(trustedRoots ?? Array.Empty<X509Certificate2>());
        var chainValidator = new CertificateChainValidator(store, options, NullLogger<CertificateChainValidator>.Instance);
        return new XmlSignatureVerifier(chainValidator, options, NullLogger<XmlSignatureVerifier>.Instance);
    }

    [Fact]
    public void Verify_Real_Misa_CashRegister_Xml_Should_Pass_Signature_Map_12_To_10_And_Warn_Offline_Ca()
    {
        var xmlBytes = SampleDataLocator.TryReadBytes("2C26MYY_00000913.xml")
            ?? SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice().XmlBytes;

        var invoice = _parser.Parse(xmlBytes);
        var verifier = CreateVerifier();

        var result = verifier.Verify(xmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.SigningTime.Status.Should().Be(AuditCheckStatus.PASS);
        result.SigningTimeUtc.Should().Be(new DateTimeOffset(2026, 11, 25, 7, 46, 3, TimeSpan.Zero));
        result.CaChain.Status.Should().Be(AuditCheckStatus.WARNING);
        result.CaChain.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(CertificateChainValidator.OfflineErrorCode);
        result.Notes.Should().Contain(n => n.StartsWith(SellerIdentityMatcher.MappedNoteCode, StringComparison.Ordinal));
        result.Notes.Should().Contain("CQT_SIGNATURE_NOT_REQUIRED_CASH_REGISTER");
    }

    [Fact]
    public void Verify_Tampered_TgTTTBSo_By_One_Digit_Must_Return_Signature_Fail()
    {
        var originalBytes = SampleDataLocator.TryReadBytes("2C26MYY_00000913.xml")
            ?? SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice().XmlBytes;

        var originalXml = Encoding.UTF8.GetString(originalBytes);
        originalXml.Should().Contain("<TgTTTBSo>300000.000000</TgTTTBSo>");

        var tamperedXml = originalXml.Replace("<TgTTTBSo>300000.000000</TgTTTBSo>", "<TgTTTBSo>300001.000000</TgTTTBSo>");
        var tamperedBytes = Encoding.UTF8.GetBytes(tamperedXml);

        var invoice = _parser.Parse(tamperedBytes);
        var verifier = CreateVerifier();
        var result = verifier.Verify(tamperedBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        XmlAuditEngine.ComputeOverallStatus(result.Checks).Should().Be(AuditStatus.INVALID);
    }

    [Fact]
    public void Verify_Tampered_SigningTime_Must_Return_Signature_Fail()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice();
        var tamperedXml = Encoding.UTF8.GetString(generated.XmlBytes)
            .Replace("<SigningTime>2026-11-25T14:46:03</SigningTime>", "<SigningTime>2026-11-25T14:46:04</SigningTime>");
        var tamperedBytes = Encoding.UTF8.GetBytes(tamperedXml);

        var invoice = _parser.Parse(tamperedBytes);
        var verifier = CreateVerifier();
        var result = verifier.Verify(tamperedBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
    }

    [Fact]
    public void Verify_12Digit_Cccd_Vs_10Digit_Cert_Mst_Should_Fail_When_Neither_Cn_Nor_LegacyMst_Matches()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            sellerTaxCode: "056169000243",
            sellerName: "HỘ KINH DOANH NGUYỄN VĂN A",
            certTaxCode: "4201400541",
            certCommonName: "LẠI THỊ NGỌC LAN");

        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier();

        // Mismatched CN and no legacy tax code -> FAIL
        var failResult = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);
        failResult.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        failResult.Signature.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be("MST_12_TO_10_MAPPING_FAILED");

        // Matching company legacy tax code -> PASS with MST_12_TO_10_MAPPED note
        var legacyResult = verifier.Verify(
            generated.XmlBytes,
            invoice,
            new SignatureVerificationContext("056169000243", "4201400541"));
        legacyResult.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        legacyResult.Notes.Should().Contain(n => n.StartsWith(SellerIdentityMatcher.MappedNoteCode, StringComparison.Ordinal));
    }

    [Fact]
    public void Verify_Should_Warn_CaChain_Revocation_Not_Checked_When_Trusted_Root_But_NoCheck_Mode()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(wrapInTDiep: true);
        var invoice = _parser.Parse(generated.XmlBytes);

        var verifierWithRoot = CreateVerifier(trustedRoots: new[] { generated.RootCa }, revocationMode: X509RevocationMode.NoCheck);
        var trustedResult = verifierWithRoot.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        trustedResult.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        trustedResult.SigningTime.Status.Should().Be(AuditCheckStatus.PASS);

        // Issue #15: a structurally trusted chain without revocation checking must never be reported as PASS.
        trustedResult.CaChain.Status.Should().Be(AuditCheckStatus.WARNING);
        trustedResult.CaChain.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationNotCheckedErrorCode);
        trustedResult.CaChain.Details.Should().ContainKey("revocationCheck")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationCheckDisabled);
    }

    [Fact]
    public void Verify_Should_Warn_CaChain_Revocation_Unknown_In_Online_Mode_When_Certificate_Has_No_Reachable_Ocsp_Crl()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(wrapInTDiep: true);
        var invoice = _parser.Parse(generated.XmlBytes);

        // Self-signed test root publishes no OCSP/CRL endpoint -> Online mode yields RevocationStatusUnknown / OfflineRevocation.
        // Issue #15: the chain connects to CustomRootTrust, but unknown revocation status MUST surface as WARNING, never PASS.
        var verifierOnline = CreateVerifier(trustedRoots: new[] { generated.RootCa }, revocationMode: X509RevocationMode.Online);
        var result = verifierOnline.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.SigningTime.Status.Should().Be(AuditCheckStatus.PASS);
        result.CaChain.Status.Should().Be(AuditCheckStatus.WARNING);
        result.CaChain.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationUnknownErrorCode);
        result.CaChain.Details.Should().ContainKey("revocationCheck")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationCheckUnavailable);
    }

    [Fact]
    public void Verify_Xsw_Signature_Only_Signing_SigningTime_Without_DLHDon_Reference_Must_Fail()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(includeDlhdonReference: false);
        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.MissingInvoiceReferenceErrorCode);
        XmlAuditEngine.ComputeOverallStatus(result.Checks).Should().Be(AuditStatus.INVALID);
    }

    [Fact]
    public void Verify_Xsw_Duplicate_DLHDon_Id_Wrapping_Attack_Must_Fail()
    {
        var original = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice();
        var originalXml = Encoding.UTF8.GetString(original.XmlBytes);

        // Extract the legitimately signed <DLHDon Id="TESTTXN12345">...</DLHDon> and <DSCKS>...</DSCKS>
        var dlhdonStart = originalXml.IndexOf("<DLHDon ", StringComparison.Ordinal);
        var dlhdonEnd = originalXml.IndexOf("</DLHDon>", StringComparison.Ordinal) + "</DLHDon>".Length;
        var signedDlhdon = originalXml[dlhdonStart..dlhdonEnd];
        var tamperedDlhdon = signedDlhdon.Replace("<TgTTTBSo>300000.000000</TgTTTBSo>", "<TgTTTBSo>999000.000000</TgTTTBSo>");

        var dscksStart = originalXml.IndexOf("<DSCKS>", StringComparison.Ordinal);
        var dscksEnd = originalXml.IndexOf("</DSCKS>", StringComparison.Ordinal) + "</DSCKS>".Length;
        var signedDscks = originalXml[dscksStart..dscksEnd];

        // Place the legitimate signed <DLHDon Id="TESTTXN12345"> inside a decoy header BEFORE <DLieu><HDon>,
        // so SignedXml.GetIdElement resolves to the decoy while XmlInvoiceParser reads the tampered <HDon><DLHDon>.
        var wrappedXml =
            $"<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            $"<TDiep>" +
            $"<TTChung><PBan>2.1.0</PBan><Decoy>{signedDlhdon}</Decoy></TTChung>" +
            $"<DLieu><HDon>{tamperedDlhdon}<MCCQT>M2-26-76AH1-00003000992</MCCQT>{signedDscks}</HDon></DLieu>" +
            $"</TDiep>";

        var wrappedBytes = Encoding.UTF8.GetBytes(wrappedXml);
        var invoice = _parser.Parse(wrappedBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { original.RootCa });

        var result = verifier.Verify(wrappedBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().BeOneOf(XmlSignatureVerifier.MissingInvoiceReferenceErrorCode, "SIGNATURE_MALFORMED");
        XmlAuditEngine.ComputeOverallStatus(result.Checks).Should().Be(AuditStatus.INVALID);
    }

    [Fact]
    public void Verify_Xsw_Signature_Pointing_To_Decoy_Element_Instead_Of_DLHDon_Must_Fail()
    {
        var original = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice();
        var originalXml = Encoding.UTF8.GetString(original.XmlBytes);

        // Move the signed <DLHDon Id="TESTTXN12345"> into a decoy node, and give the real <HDon><DLHDon> a different Id
        // with a tampered total amount so the signature cryptographically validates against #TESTTXN12345 (the decoy)
        // while the parser reads #REAL_TAMPERED_ID.
        var dlhdonStart = originalXml.IndexOf("<DLHDon ", StringComparison.Ordinal);
        var dlhdonEnd = originalXml.IndexOf("</DLHDon>", StringComparison.Ordinal) + "</DLHDon>".Length;
        var signedDecoyDlhdon = originalXml[dlhdonStart..dlhdonEnd];
        var tamperedRealDlhdon = signedDecoyDlhdon
            .Replace("Id=\"TESTTXN12345\"", "Id=\"REAL_TAMPERED_ID\"")
            .Replace("<TgTTTBSo>300000.000000</TgTTTBSo>", "<TgTTTBSo>999000.000000</TgTTTBSo>");

        var dscksStart = originalXml.IndexOf("<DSCKS>", StringComparison.Ordinal);
        var dscksEnd = originalXml.IndexOf("</DSCKS>", StringComparison.Ordinal) + "</DSCKS>".Length;
        var signedDscks = originalXml[dscksStart..dscksEnd];

        var wrappedXml =
            $"<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            $"<TDiep>" +
            $"<TTChung><PBan>2.1.0</PBan><Decoy>{signedDecoyDlhdon}</Decoy></TTChung>" +
            $"<DLieu><HDon>{tamperedRealDlhdon}<MCCQT>M2-26-76AH1-00003000992</MCCQT>{signedDscks}</HDon></DLieu>" +
            $"</TDiep>";

        var wrappedBytes = Encoding.UTF8.GetBytes(wrappedXml);
        var invoice = _parser.Parse(wrappedBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { original.RootCa });

        var result = verifier.Verify(wrappedBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.MissingInvoiceReferenceErrorCode);
        XmlAuditEngine.ComputeOverallStatus(result.Checks).Should().Be(AuditStatus.INVALID);
    }

    [Fact]
    public void Verify_Enveloped_Empty_Uri_Reference_Should_Pass()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(useEmptyEnvelopedReference: true);
        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
    }

    [Fact]
    public void Verify_Coded_NonCashRegister_Invoice_Missing_CqtSignature_Only_Should_Warn()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: "1",
            serialCode: "C26TAA",
            mccqt: "001234567890ABCDEF",
            includeCqtSignature: false);

        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
        result.Notes.Should().Contain(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
    }

    [Fact]
    public void Verify_Coded_NonCashRegister_Invoice_Missing_Both_CqtSignature_And_Mccqt_Should_Fail()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: "1",
            serialCode: "C26TAA",
            mccqt: null,
            includeCqtSignature: false);

        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
        XmlAuditEngine.ComputeOverallStatus(result.Checks).Should().Be(AuditStatus.INVALID);
    }

    [Fact]
    public void Verify_Coded_NonCashRegister_Invoice_Missing_Mccqt_Only_Should_Warn()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: "1",
            serialCode: "C26TAA",
            mccqt: null,
            includeCqtSignature: true);

        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
        result.Notes.Should().Contain(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
    }

    [Fact]
    public void Verify_Coded_NonCashRegister_Invoice_With_Valid_CqtSignature_And_Mccqt_Should_Pass()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: "1",
            serialCode: "C26TAA",
            mccqt: "001234567890ABCDEF",
            includeCqtSignature: true);

        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.Signature.Details.Should().ContainKey("cqtSignature").WhoseValue.Should().Be("VALID");
    }

    [Fact]
    public void Verify_Uncoded_Invoice_Starting_With_K_Without_CqtSignature_Should_Pass()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: "1",
            serialCode: "K26DAB",
            mccqt: null,
            includeCqtSignature: false);

        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.Notes.Should().Contain("CQT_SIGNATURE_NOT_PRESENT");
    }

    private sealed class InMemoryTrustedCaStore : ITrustedCaStore
    {
        private readonly IReadOnlyList<X509Certificate2> _roots;

        public InMemoryTrustedCaStore(IReadOnlyList<X509Certificate2> roots)
        {
            _roots = roots;
        }

        public string SourcePath => "in-memory-test-ca";
        public IReadOnlyList<X509Certificate2> GetRoots() => _roots;
        public IReadOnlyList<X509Certificate2> GetIntermediates() => Array.Empty<X509Certificate2>();
    }
}
