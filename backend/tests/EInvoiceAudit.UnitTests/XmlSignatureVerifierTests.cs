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
    public void Verify_Should_Pass_CaChain_When_Custom_Root_Ca_Is_Trusted()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(wrapInTDiep: true);
        var invoice = _parser.Parse(generated.XmlBytes);

        var verifierWithRoot = CreateVerifier(trustedRoots: new[] { generated.RootCa });
        var trustedResult = verifierWithRoot.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);

        trustedResult.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        trustedResult.SigningTime.Status.Should().Be(AuditCheckStatus.PASS);
        trustedResult.CaChain.Status.Should().Be(AuditCheckStatus.PASS);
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
