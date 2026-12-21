using System.Security.Cryptography.X509Certificates;
using System.Text;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public class XmlSignatureVerifierTests
{
    private const string MisaDigitLeadingId = "50TESTAB031M";

    private readonly XmlInvoiceParser _parser = new();

    private static XmlSignatureVerifier CreateVerifier(
        IReadOnlyList<X509Certificate2>? trustedRoots = null,
        X509RevocationMode revocationMode = X509RevocationMode.NoCheck,
        IReadOnlyList<X509Certificate2>? cqtRoots = null)
    {
        var options = Options.Create(new SignatureVerifierOptions
        {
            VnCaCertsPath = Path.Combine(Path.GetTempPath(), "non-existent-vn-ca-" + Guid.NewGuid().ToString("N")),
            RevocationMode = revocationMode,
            DisableCertificateDownloads = true
        });
        var store = new InMemoryTrustedCaStore(trustedRoots ?? Array.Empty<X509Certificate2>());
        var chainValidator = new CertificateChainValidator(store, options, NullLogger<CertificateChainValidator>.Instance);
        return new XmlSignatureVerifier(chainValidator, TestCqtValidator.Create(options, cqtRoots), options, NullLogger<XmlSignatureVerifier>.Instance);
    }

    [Fact]
    public void Verify_Generated_Misa_CashRegister_Xml_Should_Pass_Signature_Map_12_To_10_And_Warn_Offline_Ca()
    {
        AssertMisaCashRegisterSignature(SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice().XmlBytes);
    }

    [SampleDataFact(SampleData.CashRegisterXml)]
    public void Verify_Real_Misa_CashRegister_Xml_Should_Pass_Signature_Map_12_To_10_And_Warn_Offline_Ca()
    {
        AssertMisaCashRegisterSignature(SampleData.Read(SampleData.CashRegisterXml));
    }

    [SampleDataFact(SampleData.CashRegisterXml)]
    public void Verify_Real_Misa_Xml_With_Digit_Leading_DLHDon_Id_Should_Pass_Signature()
    {
        var (xmlBytes, invoice) = SampleData.FindFiles(SampleData.CashRegisterXml)
            .Select(File.ReadAllBytes)
            .Select(bytes => (bytes, _parser.Parse(bytes)))
            .First(sample => char.IsAsciiDigit(sample.Item2.LookupCode![0]));

        var result = CreateVerifier().Verify(xmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS, result.Signature.Message);
        result.SigningTime.Status.Should().Be(AuditCheckStatus.PASS);
        result.SigningTimeUtc.Should().Be(SignedAt(xmlBytes));
    }

    private static DateTimeOffset SignedAt(byte[] xmlBytes) =>
        new(DateTime.Parse(SampleData.XmlValue(xmlBytes, "SigningTime")!, System.Globalization.CultureInfo.InvariantCulture), TimeSpan.FromHours(7));

    private void AssertMisaCashRegisterSignature(byte[] xmlBytes)
    {
        var invoice = _parser.Parse(xmlBytes);
        var verifier = CreateVerifier();

        var result = verifier.Verify(xmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.SigningTime.Status.Should().Be(AuditCheckStatus.PASS);
        result.SigningTimeUtc.Should().Be(SignedAt(xmlBytes));
        result.CaChain.Status.Should().Be(AuditCheckStatus.WARNING);
        result.CaChain.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(CertificateChainValidator.OfflineErrorCode);
        result.Notes.Should().Contain(n => n.StartsWith(SellerIdentityMatcher.MappedNoteCode, StringComparison.Ordinal));
        result.Notes.Should().Contain("CQT_SIGNATURE_NOT_REQUIRED_CASH_REGISTER");
    }

    [Fact]
    public void Verify_Tampered_TgTTTBSo_By_One_Digit_Must_Return_Signature_Fail()
    {
        var originalBytes = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice().XmlBytes;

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
            .Replace("<SigningTime>2026-11-25T14:30:00</SigningTime>", "<SigningTime>2026-11-25T14:30:01</SigningTime>");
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
            sellerTaxCode: "099000000243",
            sellerName: "HỘ KINH DOANH NGUYỄN VĂN A",
            certTaxCode: "9900000101",
            certCommonName: "MẪU THỊ GIẢ LẬP");

        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier();

        var failResult = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);
        failResult.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        failResult.Signature.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be("MST_12_TO_10_MAPPING_FAILED");

        var legacyResult = verifier.Verify(
            generated.XmlBytes,
            invoice,
            new SignatureVerificationContext("099000000243", "9900000101"));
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

        var verifierOnline = CreateVerifier(trustedRoots: new[] { generated.RootCa }, revocationMode: X509RevocationMode.Online);
        var result = verifierOnline.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.SigningTime.Status.Should().Be(AuditCheckStatus.PASS);
        result.CaChain.Status.Should().Be(AuditCheckStatus.WARNING);
        result.CaChain.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationUnknownErrorCode);
        result.CaChain.Details.Should().ContainKey("revocationCheck")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationCheckInconclusive);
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

    [Theory]
    [InlineData(SignedInvoiceXmlFactory.DefaultDlhdonId)]
    [InlineData(MisaDigitLeadingId)]
    public void Verify_Xsw_Duplicate_DLHDon_Id_Wrapping_Attack_Must_Fail(string dlhdonId)
    {
        var original = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(dlhdonId: dlhdonId);
        var originalXml = Encoding.UTF8.GetString(original.XmlBytes);

        var dlhdonStart = originalXml.IndexOf("<DLHDon ", StringComparison.Ordinal);
        var dlhdonEnd = originalXml.IndexOf("</DLHDon>", StringComparison.Ordinal) + "</DLHDon>".Length;
        var signedDlhdon = originalXml[dlhdonStart..dlhdonEnd];
        var tamperedDlhdon = signedDlhdon.Replace("<TgTTTBSo>300000.000000</TgTTTBSo>", "<TgTTTBSo>999000.000000</TgTTTBSo>");

        var dscksStart = originalXml.IndexOf("<DSCKS>", StringComparison.Ordinal);
        var dscksEnd = originalXml.IndexOf("</DSCKS>", StringComparison.Ordinal) + "</DSCKS>".Length;
        var signedDscks = originalXml[dscksStart..dscksEnd];

        var wrappedXml =
            $"<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            $"<TDiep>" +
            $"<TTChung><PBan>2.1.0</PBan><Decoy>{signedDlhdon}</Decoy></TTChung>" +
            $"<DLieu><HDon>{tamperedDlhdon}<MCCQT>M2-26-99ZZ9-00009000992</MCCQT>{signedDscks}</HDon></DLieu>" +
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

    [Theory]
    [InlineData(SignedInvoiceXmlFactory.DefaultDlhdonId)]
    [InlineData(MisaDigitLeadingId)]
    public void Verify_Xsw_Signature_Pointing_To_Decoy_Element_Instead_Of_DLHDon_Must_Fail(string dlhdonId)
    {
        var original = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(dlhdonId: dlhdonId);
        var originalXml = Encoding.UTF8.GetString(original.XmlBytes);

        var dlhdonStart = originalXml.IndexOf("<DLHDon ", StringComparison.Ordinal);
        var dlhdonEnd = originalXml.IndexOf("</DLHDon>", StringComparison.Ordinal) + "</DLHDon>".Length;
        var signedDecoyDlhdon = originalXml[dlhdonStart..dlhdonEnd];
        var tamperedRealDlhdon = signedDecoyDlhdon
            .Replace($"Id=\"{dlhdonId}\"", "Id=\"REAL_TAMPERED_ID\"")
            .Replace("<TgTTTBSo>300000.000000</TgTTTBSo>", "<TgTTTBSo>999000.000000</TgTTTBSo>");

        var dscksStart = originalXml.IndexOf("<DSCKS>", StringComparison.Ordinal);
        var dscksEnd = originalXml.IndexOf("</DSCKS>", StringComparison.Ordinal) + "</DSCKS>".Length;
        var signedDscks = originalXml[dscksStart..dscksEnd];

        var wrappedXml =
            $"<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            $"<TDiep>" +
            $"<TTChung><PBan>2.1.0</PBan><Decoy>{signedDecoyDlhdon}</Decoy></TTChung>" +
            $"<DLieu><HDon>{tamperedRealDlhdon}<MCCQT>M2-26-99ZZ9-00009000992</MCCQT>{signedDscks}</HDon></DLieu>" +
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
    public void Stock_SignedXml_Cannot_Resolve_Digit_Leading_Id_Which_Is_Why_The_Verifier_Overrides_GetIdElement()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(dlhdonId: MisaDigitLeadingId);
        var document = SecureXmlLoader.Load(generated.XmlBytes);

        new System.Security.Cryptography.Xml.SignedXml(document).GetIdElement(document, MisaDigitLeadingId)
            .Should().BeNull("'50TESTAB031M' is not an XML NCName, so the platform lookup refuses it");
        new InvoiceSignedXml(document).GetIdElement(document, MisaDigitLeadingId)
            .Should().NotBeNull().And.Subject.As<System.Xml.XmlElement>().LocalName.Should().Be("DLHDon");
    }

    [Fact]
    public void Verify_Digit_Leading_DLHDon_Id_Reference_Should_Pass()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(dlhdonId: MisaDigitLeadingId);
        var invoice = _parser.Parse(generated.XmlBytes);

        var result = CreateVerifier(trustedRoots: new[] { generated.RootCa })
            .Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS, result.Signature.Message);
        result.SigningTime.Status.Should().Be(AuditCheckStatus.PASS);
    }

    [Fact]
    public void Verify_Digit_Leading_DLHDon_Id_With_Tampered_Amount_Must_Fail()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(dlhdonId: MisaDigitLeadingId);
        var tamperedBytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(generated.XmlBytes)
            .Replace("<TgTTTBSo>300000.000000</TgTTTBSo>", "<TgTTTBSo>300001.000000</TgTTTBSo>"));
        var invoice = _parser.Parse(tamperedBytes);

        var result = CreateVerifier(trustedRoots: new[] { generated.RootCa })
            .Verify(tamperedBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Signature.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be("SIGNATURE_INVALID");
    }

    [Theory]
    [InlineData("HDON01")]
    [InlineData("9HDON01")]
    public void Verify_Reference_To_Ancestor_HDon_Enclosing_DLHDon_Should_Pass(string hdonId)
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            dlhdonId: MisaDigitLeadingId,
            hdonId: hdonId,
            referenceHdonInsteadOfDlhdon: true);
        Encoding.UTF8.GetString(generated.XmlBytes).Should().Contain($"<Reference URI=\"#{hdonId}\">");
        var invoice = _parser.Parse(generated.XmlBytes);

        var result = CreateVerifier(trustedRoots: new[] { generated.RootCa })
            .Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS, result.Signature.Message);
    }

    [Fact]
    public void Verify_Xsw_Ancestor_Reference_To_Moved_Signed_HDon_Must_Fail()
    {
        var original = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            dlhdonId: MisaDigitLeadingId,
            hdonId: "HDON01",
            referenceHdonInsteadOfDlhdon: true);
        var originalXml = Encoding.UTF8.GetString(original.XmlBytes);

        var hdonStart = originalXml.IndexOf("<HDon ", StringComparison.Ordinal);
        var hdonEnd = originalXml.IndexOf("</HDon>", StringComparison.Ordinal) + "</HDon>".Length;
        var signedHdon = originalXml[hdonStart..hdonEnd];

        var tamperedHdon = signedHdon
            .Replace("<HDon Id=\"HDON01\">", "<HDon>")
            .Replace($"<DLHDon Id=\"{MisaDigitLeadingId}\">", "<DLHDon Id=\"REAL_TAMPERED_ID\">")
            .Replace("<TgTTTBSo>300000.000000</TgTTTBSo>", "<TgTTTBSo>999000.000000</TgTTTBSo>");
        var wrappedXml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<TDiep>" +
            $"<TTChung><PBan>2.1.0</PBan><Decoy>{signedHdon}</Decoy></TTChung>" +
            $"<DLieu>{tamperedHdon}</DLieu>" +
            "</TDiep>";

        var wrappedBytes = Encoding.UTF8.GetBytes(wrappedXml);
        var invoice = _parser.Parse(wrappedBytes);
        invoice.Totals.TotalAmount.Should().Be(999000m);

        var result = CreateVerifier(trustedRoots: new[] { original.RootCa })
            .Verify(wrappedBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.MissingInvoiceReferenceErrorCode);
        XmlAuditEngine.ComputeOverallStatus(result.Checks).Should().Be(AuditStatus.INVALID);
    }

    [Fact]
    public void Verify_Xsw_DLHDon_Reference_With_XPath_Filter_Excluding_Amounts_Must_Fail()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            dlhdonId: MisaDigitLeadingId,
            xpathFilterTransform: "not(ancestor-or-self::TgTTTBSo)");
        var tamperedBytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(generated.XmlBytes)
            .Replace("<TgTTTBSo>300000.000000</TgTTTBSo>", "<TgTTTBSo>999000.000000</TgTTTBSo>"));
        var invoice = _parser.Parse(tamperedBytes);

        var result = CreateVerifier(trustedRoots: new[] { generated.RootCa })
            .Verify(tamperedBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.MissingInvoiceReferenceErrorCode);
    }

    [Fact]
    public void Verify_Digit_Leading_DLHDon_Id_Duplicated_Elsewhere_Must_Fail()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(dlhdonId: MisaDigitLeadingId);
        var duplicatedBytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(generated.XmlBytes)
            .Replace("<MCCQT>", $"<TTKhac id=\"{MisaDigitLeadingId}\"></TTKhac><MCCQT>"));
        var invoice = _parser.Parse(duplicatedBytes);

        var result = CreateVerifier(trustedRoots: new[] { generated.RootCa })
            .Verify(duplicatedBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.MissingInvoiceReferenceErrorCode);
    }

    [Theory]
    [InlineData("50TESTAB031M' or '1'='1")]
    [InlineData("50TESTAB031M\"] | //*[@Id=\"50TESTAB031M")]
    [InlineData("50TESTAB031M ")]
    [InlineData("xpointer(id('50TESTAB031M'))")]
    [InlineData("50TESTAB031M/../DLHDon")]
    public void Verify_Reference_Uri_With_Injection_Or_Unsafe_Characters_Must_Fail(string forgedId)
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(dlhdonId: MisaDigitLeadingId);
        var forgedUri = System.Security.SecurityElement.Escape("#" + forgedId);
        var forgedBytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(generated.XmlBytes)
            .Replace($"<Reference URI=\"#{MisaDigitLeadingId}\">", $"<Reference URI=\"{forgedUri}\">"));
        forgedBytes.Should().NotEqual(generated.XmlBytes);
        var invoice = _parser.Parse(forgedBytes);

        var result = CreateVerifier(trustedRoots: new[] { generated.RootCa })
            .Verify(forgedBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.MissingInvoiceReferenceErrorCode);
    }

    [Theory]
    [InlineData("50TESTAB031M", true)]
    [InlineData("TST_ABCD8M43", true)]
    [InlineData("8b000000-0000-4000-8000-000000000001", true)]
    [InlineData("a.b", true)]
    [InlineData("", false)]
    [InlineData("50TESTAB031M' or '1'='1", false)]
    [InlineData("id with space", false)]
    [InlineData("50FA\"]", false)]
    [InlineData("Đ50FA", false)]
    public void IsSafeId_Should_Only_Accept_Ascii_Letters_Digits_Dot_Underscore_Hyphen(string id, bool expected)
    {
        XmlSignatureReferences.IsSafeId(id).Should().Be(expected);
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

    [Theory]
    [InlineData("1", "C26MAA")]
    [InlineData("2", "C26MGL")]
    public void Verify_Coded_CashRegister_Invoice_Missing_Mccqt_Should_Warn(string templateCode, string serialCode)
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: templateCode,
            serialCode: serialCode,
            mccqt: null);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, _parser.Parse(generated.XmlBytes), SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.MissingCashRegisterCodeErrorCode);
        result.Notes.Should().Contain(XmlSignatureVerifier.MissingCashRegisterCodeErrorCode);
    }

    [Fact]
    public void Verify_CashRegister_Invoice_With_Mccqt_Should_Still_Pass_Without_A_Cqt_Signature()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice();
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, _parser.Parse(generated.XmlBytes), SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.Notes.Should().NotContain(XmlSignatureVerifier.MissingCashRegisterCodeErrorCode);
    }

    [Theory]
    [InlineData("</HDon>", "<DLHDon><NDHDon><TToan><TgTTTBSo>1</TgTTTBSo></TToan></NDHDon></DLHDon></HDon>")]
    [InlineData("</HDon>", "<Khac><DLHDon xmlns=\"urn:other\" /></Khac></HDon>")]
    [InlineData("</DLieu>", "<HDon><DLHDon /></HDon></DLieu>")]
    public void Verify_Should_Fail_When_Another_Invoice_Data_Element_Is_Added_Beside_The_Signed_One(string original, string replacement)
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(wrapInTDiep: true);
        var xml = System.Text.Encoding.UTF8.GetString(generated.XmlBytes);
        xml.Split(original).Should().HaveCount(2);
        var tampered = System.Text.Encoding.UTF8.GetBytes(xml.Replace(original, replacement));
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var untouched = verifier.Verify(generated.XmlBytes, _parser.Parse(generated.XmlBytes), SignatureVerificationContext.Empty);
        var result = verifier.Verify(tampered, _parser.Parse(tampered), SignatureVerificationContext.Empty);

        untouched.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.MultipleInvoiceDataErrorCode);
        result.Signature.Details.Should().ContainKey("invoiceDataCount").WhoseValue.Should().Be("2");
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
        using var cqtRoot = TestPki.CreateRoot("CN=Test CQT Root CA, O=Test CQT, C=VN");
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: "1",
            serialCode: "C26TAA",
            mccqt: "001234567890ABCDEF",
            includeCqtSignature: true,
            cqtIssuer: cqtRoot);

        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa }, cqtRoots: new[] { TestPki.PublicOnly(cqtRoot) });

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.Signature.Details.Should().ContainKey("cqtSignature").WhoseValue.Should().Be("VALID");
        result.Signature.Details.Should().ContainKey("cqtCertificateTrust").WhoseValue.Should().Be(CqtCertificateValidator.TrustedCode);
    }

    [Fact]
    public void Verify_Uncoded_Invoice_Starting_With_K_Without_CqtSignature_Should_Pass()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: "1",
            serialCode: "K26TAB",
            mccqt: null,
            includeCqtSignature: false);

        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.Notes.Should().Contain("CQT_SIGNATURE_NOT_PRESENT");
    }

    [Fact]
    public void Verify_Coded_Sales_Invoice_Template_2_Without_Cqt_Signature_And_Mccqt_Must_Fail_Not_Be_Exempted_As_Cash_Register()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: "2",
            serialCode: "C26TAA",
            mccqt: null,
            includeCqtSignature: false);

        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        invoice.IsCashRegisterInvoice.Should().BeFalse();
        result.Signature.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Signature.Details.Should().ContainKey("isCashRegister").WhoseValue.Should().Be("false");
        result.Signature.Details.Should().ContainKey("cqtSignature").WhoseValue.Should().Be("NOT_PRESENT");
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
        result.Notes.Should().NotContain("CQT_SIGNATURE_NOT_REQUIRED_CASH_REGISTER");
        XmlAuditEngine.ComputeOverallStatus(result.Checks).Should().Be(AuditStatus.INVALID);
    }

    [Fact]
    public void Verify_Coded_Sales_Invoice_Template_2_With_Mccqt_But_Without_Cqt_Signature_Should_Warn()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: "2",
            serialCode: "C26TAA",
            mccqt: "001234567890ABCDEF",
            includeCqtSignature: false);

        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Signature.Details.Should().ContainKey("isCashRegister").WhoseValue.Should().Be("false");
        result.Signature.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
        result.Notes.Should().Contain(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
    }

    [Fact]
    public void Verify_Vat_Cash_Register_Invoice_Template_1_Serial_Marker_M_Without_Cqt_Signature_Should_Pass_Without_False_Warning()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: "1",
            serialCode: "C26MAA",
            mccqt: "M1-26-99ZZ9-00009000992",
            includeCqtSignature: false);

        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        invoice.IsCashRegisterInvoice.Should().BeTrue();
        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.Signature.Details.Should().ContainKey("isCashRegister").WhoseValue.Should().Be("true");
        result.Signature.Details.Should().ContainKey("cqtSignature").WhoseValue.Should().Be("NOT_REQUIRED_CASH_REGISTER");
        result.Signature.Details.Should().NotContainKey("errorCode");
        result.Notes.Should().Contain("CQT_SIGNATURE_NOT_REQUIRED_CASH_REGISTER");
        result.Notes.Should().NotContain(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
    }

    [Fact]
    public void Verify_Vat_Invoice_With_M1_Mccqt_Without_Cqt_Signature_Should_Be_Treated_As_Cash_Register()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            templateCode: "1",
            serialCode: "C26TAA",
            mccqt: "M1-26-99ZZ9-00009000992",
            includeCqtSignature: false);

        var invoice = _parser.Parse(generated.XmlBytes);
        var verifier = CreateVerifier(trustedRoots: new[] { generated.RootCa });

        var result = verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.Signature.Details.Should().ContainKey("isCashRegister").WhoseValue.Should().Be("true");
        result.Notes.Should().NotContain(XmlSignatureVerifier.MissingCqtSignatureErrorCode);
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
