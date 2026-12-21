using System.Security.Cryptography.X509Certificates;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.XmlAudit;
using EInvoiceAudit.TestFixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public sealed class SigningTimeCoverageTests
{
    private static readonly DateTimeOffset GenuineSigningTimeUtc = new(2026, 11, 25, 7, 30, 0, TimeSpan.Zero);
    private const string BackdatedForgedSigningTimeLocal = "2026-06-01T09:00:00";

    private readonly XmlInvoiceParser _parser = new();

    [Fact]
    public void Signed_SigningTime_Referenced_By_SignedInfo_Should_Pass_And_Be_Trusted()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice();

        var result = Verify(generated);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.SigningTime.Status.Should().Be(AuditCheckStatus.PASS);
        result.SigningTime.Details.Should().ContainKey("signingTimeCoverage").WhoseValue.Should().Be("Signed");
        result.SigningTime.Details.Should().NotContainKey("ignoredUnsignedSigningTimeCount");
        result.SigningTimeUtc.Should().Be(GenuineSigningTimeUtc);
    }

    [Fact]
    public void Generated_Misa_Invoice_Should_Locate_SigningTime_Inside_Referenced_Object()
    {
        AssertSigningTimeInsideReferencedObject(SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice().XmlBytes);
    }

    [SampleDataFact(SampleData.CashRegisterXml)]
    public void Real_Misa_Invoice_Should_Locate_SigningTime_Inside_Referenced_Object()
    {
        AssertSigningTimeInsideReferencedObject(SampleData.Read(SampleData.CashRegisterXml));
    }

    private static void AssertSigningTimeInsideReferencedObject(byte[] xmlBytes)
    {
        var document = SecureXmlLoader.Load(xmlBytes);
        var sellerSignature = XmlNodeHelpers.FindSignature(
            XmlNodeHelpers.Child(XmlNodeHelpers.Child(XmlNodeHelpers.FindInvoiceRoot(document), "DSCKS"), "NBan"))!;

        var location = SignedSigningTimeLocator.Locate(document, sellerSignature);

        location.Coverage.Should().Be(SigningTimeCoverage.Signed);
        location.SignedValue.Should().NotBeNullOrEmpty().And.Be(SampleData.XmlValue(xmlBytes, "SigningTime"));
        location.UnsignedCount.Should().Be(0);
    }

    [Fact]
    public void SigningTime_Outside_Signed_Area_Should_Be_Ignored_And_Chain_Evaluated_At_Current_Time()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            signingTimeLocal: BackdatedForgedSigningTimeLocal,
            signingTimePlacement: SigningTimePlacement.UnsignedObject);

        var result = Verify(generated);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.SigningTime.Status.Should().Be(AuditCheckStatus.WARNING);
        result.SigningTime.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.SigningTimeNotSignedErrorCode);
        result.SigningTime.Details.Should().ContainKey("unsignedSigningTime")
            .WhoseValue.Should().Be(BackdatedForgedSigningTimeLocal);
        result.SigningTimeUtc.Should().BeNull();

        var chainVerificationTime = DateTimeOffset.Parse(result.CaChain.Details!["verificationTimeUtc"]!);
        chainVerificationTime.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void Injected_Backdated_SigningTime_Must_Not_Rescue_Invoice_Signed_After_Certificate_Expiry()
    {
        var signedAfterExpiry = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            signingTimeLocal: "2029-03-01T10:00:00");
        var tampered = signedAfterExpiry with
        {
            XmlBytes = SignedInvoiceXmlFactory.InjectUnsignedSigningTimeObject(
                signedAfterExpiry.XmlBytes,
                BackdatedForgedSigningTimeLocal,
                objectId: "ForgedSigningTime")
        };

        var result = Verify(tampered);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.SigningTime.Status.Should().Be(AuditCheckStatus.FAIL);
        result.SigningTime.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be("SIGNING_TIME_OUTSIDE_CERT_VALIDITY");
        result.SigningTime.Details.Should().ContainKey("ignoredUnsignedSigningTimeCount").WhoseValue.Should().Be("1");
        result.SigningTime.Details.Should().ContainKey("unsignedSigningTime")
            .WhoseValue.Should().Be(BackdatedForgedSigningTimeLocal);
        result.SigningTimeUtc.Should().Be(new DateTimeOffset(2029, 3, 1, 3, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Injected_SigningTime_Reusing_Signed_Object_Id_Must_Never_Be_Trusted()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice();
        var tampered = generated with
        {
            XmlBytes = SignedInvoiceXmlFactory.InjectUnsignedSigningTimeObject(
                generated.XmlBytes,
                BackdatedForgedSigningTimeLocal,
                objectId: "SigningTime")
        };

        var result = Verify(tampered);

        result.SigningTimeUtc.Should().NotBe(new DateTimeOffset(2026, 6, 1, 2, 0, 0, TimeSpan.Zero));
        result.SigningTime.Status.Should().NotBe(AuditCheckStatus.PASS);
        result.SigningTime.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.SigningTimeNotSignedErrorCode);
    }

    [Fact]
    public void Missing_SigningTime_Should_Warn_And_Not_Be_Trusted()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            signingTimePlacement: SigningTimePlacement.Absent);

        var result = Verify(generated);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.SigningTime.Status.Should().Be(AuditCheckStatus.WARNING);
        result.SigningTime.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.SigningTimeMissingErrorCode);
        result.SigningTimeUtc.Should().BeNull();
    }

    [Fact]
    public void Conflicting_Signed_SigningTimes_Should_Warn_Ambiguous_And_Not_Be_Trusted()
    {
        var generated = SignedInvoiceXmlFactory.CreateSignedCashRegisterInvoice(
            conflictingSignedSigningTimeLocal: "2026-11-26T08:00:00");

        var result = Verify(generated);

        result.Signature.Status.Should().Be(AuditCheckStatus.PASS);
        result.SigningTime.Status.Should().Be(AuditCheckStatus.WARNING);
        result.SigningTime.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(XmlSignatureVerifier.SigningTimeAmbiguousErrorCode);
        result.SigningTimeUtc.Should().BeNull();
    }

    private SignatureVerificationResult Verify(GeneratedSignedInvoice generated)
    {
        var invoice = _parser.Parse(generated.XmlBytes);
        var options = Options.Create(new SignatureVerifierOptions
        {
            VnCaCertsPath = "in-memory",
            RevocationMode = X509RevocationMode.NoCheck,
            DisableCertificateDownloads = true
        });
        var chainValidator = new CertificateChainValidator(
            new SingleRootTrustStore(generated.RootCa),
            options,
            NullLogger<CertificateChainValidator>.Instance);
        var verifier = new XmlSignatureVerifier(chainValidator, TestCqtValidator.Create(options), options, NullLogger<XmlSignatureVerifier>.Instance);
        return verifier.Verify(generated.XmlBytes, invoice, SignatureVerificationContext.Empty);
    }

    private sealed class SingleRootTrustStore : ITrustedCaStore
    {
        private readonly IReadOnlyList<X509Certificate2> _roots;

        public SingleRootTrustStore(X509Certificate2 root) => _roots = new[] { root };

        public string SourcePath => "in-memory-test-ca";
        public IReadOnlyList<X509Certificate2> GetRoots() => _roots;
        public IReadOnlyList<X509Certificate2> GetIntermediates() => Array.Empty<X509Certificate2>();
    }
}
