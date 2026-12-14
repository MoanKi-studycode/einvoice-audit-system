using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.XmlAudit;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public sealed class HistoricalRevocationTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly DateTimeOffset SigningTime = Now.AddDays(-30);

    [Fact]
    public void Historical_Invoice_With_Good_Crls_Newer_Than_Signing_Time_Should_Pass()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource();
        source.Crls[pki.IntermediateCrlUrl] = pki.BuildIntermediateCrl(thisUpdate: Now.AddDays(-12), nextUpdate: Now.AddDays(-11));
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.PASS);
        result.Details.Should().ContainKey("revocationCheck")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationCheckVerified);
        result.Details.Should().ContainKey("revocationEvidence").WhoseValue.Should().Contain("GOOD via CRL");
        result.Details.Should().NotContainKey("errorCode");
        source.CrlRequests.Should().Contain(new[] { pki.IntermediateCrlUrl, pki.RootCrlUrl });
    }

    [Fact]
    public void Pem_Encoded_Crl_Served_Over_Https_Should_Be_Accepted()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource();
        source.Crls[pki.IntermediateCrlUrl] = ToPem(pki.BuildIntermediateCrl(thisUpdate: Now.AddDays(-12), nextUpdate: Now.AddDays(-11)));
        source.Crls[pki.RootCrlUrl] = ToPem(pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30)));

        Validate(pki, source).Status.Should().Be(AuditCheckStatus.PASS);
    }

    [Fact]
    public void Leaf_Revoked_Before_Signing_Time_Should_Fail_With_Revocation_Date()
    {
        using var pki = HistoricalPki.Create();
        var revokedAt = SigningTime.AddDays(-5);
        var source = new FakeRevocationDataSource();
        source.Crls[pki.IntermediateCrlUrl] = pki.BuildIntermediateCrl(
            thisUpdate: Now.AddDays(-12), nextUpdate: Now.AddDays(-11), revokedSerial: pki.Leaf.SerialNumberBytes.ToArray(), revokedAt: revokedAt);
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(CertificateChainValidator.RevokedErrorCode);
        result.Details.Should().ContainKey("revocationCheck").WhoseValue.Should().Be(CertificateChainValidator.RevocationCheckRevoked);
        result.Details.Should().ContainKey("revocationSource").WhoseValue.Should().Be(RevocationSources.Crl);
        DateTimeOffset.Parse(result.Details["revocationDateUtc"]!, System.Globalization.CultureInfo.InvariantCulture)
            .Should().BeCloseTo(revokedAt, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Leaf_Revoked_At_Exactly_Signing_Time_Should_Fail()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource();
        source.Crls[pki.IntermediateCrlUrl] = pki.BuildIntermediateCrl(
            thisUpdate: Now.AddDays(-12), nextUpdate: Now.AddDays(-11), revokedSerial: pki.Leaf.SerialNumberBytes.ToArray(), revokedAt: SigningTime);
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        Validate(pki, source).Status.Should().Be(AuditCheckStatus.FAIL);
    }

    [Fact]
    public void Leaf_Revoked_After_Signing_Time_Should_Warn_Revoked_After_Signing()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource();
        source.Crls[pki.IntermediateCrlUrl] = pki.BuildIntermediateCrl(
            thisUpdate: Now.AddDays(-12), nextUpdate: Now.AddDays(-11), revokedSerial: pki.Leaf.SerialNumberBytes.ToArray(), revokedAt: SigningTime.AddDays(3));
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.RevokedAfterSigningErrorCode);
        result.Details.Should().ContainKey("revocationCheck")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationCheckRevokedAfterSigning);
    }

    [Fact]
    public void Intermediate_Revoked_Before_Signing_Time_Should_Fail()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource();
        source.Crls[pki.IntermediateCrlUrl] = pki.BuildIntermediateCrl(thisUpdate: Now.AddDays(-12), nextUpdate: Now.AddDays(-11));
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(
            thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30), revokedSerial: pki.Intermediate.SerialNumberBytes.ToArray(), revokedAt: Now.AddDays(-90));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Details.Should().ContainKey("errorCode").WhoseValue.Should().Be(CertificateChainValidator.RevokedErrorCode);
    }

    [Fact]
    public void Unreachable_Revocation_Servers_Should_Warn_Revocation_Unknown()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource();

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationUnknownErrorCode);
        result.Details.Should().ContainKey("revocationCheck")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationCheckUnavailable);
        result.Details.Should().ContainKey("revocationEvidence").WhoseValue.Should().Contain(HistoricalRevocationChecker.CrlUnavailableReason);
        source.OcspRequests.Should().BeGreaterThan(0);
    }

    [Fact]
    public void Only_Intermediate_Unreachable_Should_Still_Warn_Not_Pass()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource();
        source.Crls[pki.IntermediateCrlUrl] = pki.BuildIntermediateCrl(thisUpdate: Now.AddDays(-12), nextUpdate: Now.AddDays(-11));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationUnknownErrorCode);
    }

    [Fact]
    public void Crl_Older_Than_Signing_Time_And_No_Longer_Current_Should_Not_Prove_Good()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource();
        source.Crls[pki.IntermediateCrlUrl] = pki.BuildIntermediateCrl(thisUpdate: SigningTime.AddDays(-2), nextUpdate: SigningTime.AddDays(-1));
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("revocationEvidence")
            .WhoseValue.Should().Contain(HistoricalRevocationChecker.CrlNotAuthoritativeReason);
    }

    [Fact]
    public void Crl_Issued_After_Certificate_Expiry_Should_Not_Prove_Good()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource();
        source.Crls[pki.IntermediateCrlUrl] = pki.BuildIntermediateCrl(thisUpdate: Now.AddDays(-1), nextUpdate: Now.AddDays(6));
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("revocationEvidence")
            .WhoseValue.Should().Contain(HistoricalRevocationChecker.CrlExpiredCertificateRemovedReason);
    }

    [Fact]
    public void Crl_Signed_By_Impostor_Key_Should_Be_Rejected()
    {
        using var pki = HistoricalPki.Create();
        using var impostor = HistoricalPki.CreateImpostorCa(pki.Intermediate.SubjectName);
        var forged = new CertificateRevocationListBuilder().Build(
            impostor, BigInteger.One, Now.AddDays(-11), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, Now.AddDays(-12));
        var source = new FakeRevocationDataSource();
        source.Crls[pki.IntermediateCrlUrl] = forged;
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("revocationEvidence")
            .WhoseValue.Should().Contain(HistoricalRevocationChecker.CrlSignatureInvalidReason);
    }

    [Fact]
    public void Ocsp_Good_Should_Pass_When_Crl_Is_Unavailable()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource
        {
            Ocsp = _ => OcspResponses.Build(pki.Leaf, pki.Intermediate, pki.IntermediateWithKey, OcspCertStatus.Good, null, Now.AddDays(-12), null)
        };
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.PASS);
        result.Details.Should().ContainKey("revocationEvidence").WhoseValue.Should().Contain("GOOD via OCSP");
    }

    [Fact]
    public void Ocsp_Revoked_Before_Signing_Time_Should_Fail()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource
        {
            Ocsp = _ => OcspResponses.Build(
                pki.Leaf, pki.Intermediate, pki.IntermediateWithKey, OcspCertStatus.Revoked, SigningTime.AddDays(-1), Now.AddDays(-12), null)
        };
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Details.Should().ContainKey("revocationSource").WhoseValue.Should().Be(RevocationSources.Ocsp);
    }

    [Fact]
    public void Ocsp_Revoked_After_Signing_Time_Should_Warn_Revoked_After_Signing()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource
        {
            Ocsp = _ => OcspResponses.Build(
                pki.Leaf, pki.Intermediate, pki.IntermediateWithKey, OcspCertStatus.Revoked, SigningTime.AddDays(2), Now.AddDays(-12), null)
        };
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.RevokedAfterSigningErrorCode);
    }

    [Fact]
    public void Ocsp_Unauthorized_Response_Should_Warn_Revocation_Unknown()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource { Ocsp = _ => new byte[] { 0x30, 0x03, 0x0A, 0x01, 0x06 } };
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationUnknownErrorCode);
        result.Details.Should().ContainKey("revocationEvidence").WhoseValue.Should().Contain("OCSP_RESPONSE_UNAUTHORIZED");
    }

    [Fact]
    public void Ocsp_Signed_By_Responder_Without_Ocsp_Signing_Eku_Should_Be_Rejected()
    {
        using var pki = HistoricalPki.Create();
        using var responder = pki.IssueResponder(withOcspSigningEku: false);
        var source = new FakeRevocationDataSource
        {
            Ocsp = _ => OcspResponses.Build(pki.Leaf, pki.Intermediate, responder, OcspCertStatus.Good, null, Now.AddDays(-12), null, embed: true)
        };
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("revocationEvidence").WhoseValue.Should().Contain("OCSP_SIGNATURE_INVALID");
    }

    [Fact]
    public void Ocsp_Signed_By_Authorized_Delegated_Responder_Should_Pass()
    {
        using var pki = HistoricalPki.Create();
        using var responder = pki.IssueResponder(withOcspSigningEku: true);
        var source = new FakeRevocationDataSource
        {
            Ocsp = _ => OcspResponses.Build(pki.Leaf, pki.Intermediate, responder, OcspCertStatus.Good, null, Now.AddDays(-12), null, embed: true)
        };
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        Validate(pki, source).Status.Should().Be(AuditCheckStatus.PASS);
    }

    [Fact]
    public void Ocsp_Good_Issued_After_Certificate_Expiry_Without_Archive_Cutoff_Should_Not_Prove_Good()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource
        {
            Ocsp = _ => OcspResponses.Build(pki.Leaf, pki.Intermediate, pki.IntermediateWithKey, OcspCertStatus.Good, null, Now.AddMinutes(-1), null)
        };
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("revocationEvidence")
            .WhoseValue.Should().Contain(HistoricalRevocationChecker.OcspExpiredCertificateReason);
    }

    [Fact]
    public void Ocsp_Good_For_Other_Certificate_Should_Not_Be_Accepted()
    {
        using var pki = HistoricalPki.Create();
        using var other = HistoricalPki.Create();
        var source = new FakeRevocationDataSource
        {
            Ocsp = _ => OcspResponses.Build(other.Leaf, pki.Intermediate, pki.IntermediateWithKey, OcspCertStatus.Good, null, Now.AddDays(-12), null)
        };
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("revocationEvidence").WhoseValue.Should().Contain("OCSP_CERT_ID_NOT_IN_RESPONSE");
    }

    [Fact]
    public void Forged_Certificate_Should_Fail_Without_Contacting_Its_Revocation_Endpoints()
    {
        using var pki = HistoricalPki.Create();
        using var impostor = HistoricalPki.CreateImpostorCa(pki.Intermediate.SubjectName);
        using var forgedLeaf = pki.IssueLeafSignedBy(impostor);
        var source = new FakeRevocationDataSource();

        var result = Validate(pki, source, leaf: forgedLeaf);

        result.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.InvalidErrorCode);
        result.Details.Should().ContainKey("chainStatus").WhoseValue.Should().Contain(nameof(X509ChainStatusFlags.NotSignatureValid));
        source.CrlRequests.Should().BeEmpty();
        source.OcspRequests.Should().Be(0);
    }

    [Fact]
    public void Offline_Mode_Should_Not_Use_Historical_Checker()
    {
        using var pki = HistoricalPki.Create();
        var source = new FakeRevocationDataSource();
        source.Crls[pki.IntermediateCrlUrl] = pki.BuildIntermediateCrl(thisUpdate: Now.AddDays(-12), nextUpdate: Now.AddDays(-11));
        source.Crls[pki.RootCrlUrl] = pki.BuildRootCrl(thisUpdate: Now.AddDays(-60), nextUpdate: Now.AddDays(30));

        var result = Validate(pki, source, X509RevocationMode.Offline);

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        source.CrlRequests.Should().BeEmpty();
        source.OcspRequests.Should().Be(0);
    }

    private static AuditCheckResultView Validate(
        HistoricalPki pki,
        FakeRevocationDataSource source,
        X509RevocationMode mode = X509RevocationMode.Online,
        X509Certificate2? leaf = null)
    {
        var options = Options.Create(new SignatureVerifierOptions
        {
            VnCaCertsPath = "in-memory",
            RevocationMode = mode,
            RevocationTimeoutSeconds = 2,
            DisableCertificateDownloads = true
        });
        var checker = new HistoricalRevocationChecker(
            source, options, TimeProvider.System, NullLogger<HistoricalRevocationChecker>.Instance);
        var validator = new CertificateChainValidator(
            new RootOnlyTrustStore(pki.Root), options, checker, NullLogger<CertificateChainValidator>.Instance);

        var result = validator.Validate(leaf ?? pki.Leaf, new[] { pki.Intermediate }, SigningTime);
        return new AuditCheckResultView(result.Status, result.Details ?? new Dictionary<string, string?>());
    }

    private static byte[] ToPem(byte[] der) => Encoding.ASCII.GetBytes(PemEncoding.WriteString("X509 CRL", der));

    private sealed record AuditCheckResultView(AuditCheckStatus Status, IReadOnlyDictionary<string, string?> Details);

    private sealed class RootOnlyTrustStore : ITrustedCaStore
    {
        private readonly IReadOnlyList<X509Certificate2> _roots;

        public RootOnlyTrustStore(X509Certificate2 root) => _roots = new[] { root };

        public string SourcePath => "in-memory-historical-ca";
        public IReadOnlyList<X509Certificate2> GetRoots() => _roots;
        public IReadOnlyList<X509Certificate2> GetIntermediates() => Array.Empty<X509Certificate2>();
    }

    private sealed class FakeRevocationDataSource : IRevocationDataSource
    {
        private int _ocspRequests;

        public Dictionary<string, byte[]> Crls { get; } = new(StringComparer.Ordinal);
        public List<string> CrlRequests { get; } = new();
        public Func<byte[], byte[]?>? Ocsp { get; init; }
        public int OcspRequests => _ocspRequests;

        public byte[]? GetCrl(Uri uri, TimeSpan timeout)
        {
            lock (CrlRequests)
            {
                CrlRequests.Add(uri.AbsoluteUri);
            }

            return Crls.TryGetValue(uri.AbsoluteUri, out var data) ? data : null;
        }

        public byte[]? PostOcsp(Uri uri, byte[] request, TimeSpan timeout)
        {
            Interlocked.Increment(ref _ocspRequests);
            new AsnReader(request, AsnEncodingRules.DER).ReadSequence().ReadSequence().ReadSequence().HasData.Should().BeTrue();
            return Ocsp?.Invoke(request);
        }
    }

    private sealed class HistoricalPki : IDisposable
    {
        private HistoricalPki(
            X509Certificate2 rootWithKey,
            X509Certificate2 intermediateWithKey,
            X509Certificate2 leaf,
            string rootCrlUrl,
            string intermediateCrlUrl)
        {
            RootWithKey = rootWithKey;
            Root = new X509Certificate2(rootWithKey.Export(X509ContentType.Cert));
            IntermediateWithKey = intermediateWithKey;
            Intermediate = new X509Certificate2(intermediateWithKey.Export(X509ContentType.Cert));
            Leaf = leaf;
            RootCrlUrl = rootCrlUrl;
            IntermediateCrlUrl = intermediateCrlUrl;
        }

        public X509Certificate2 RootWithKey { get; }
        public X509Certificate2 Root { get; }
        public X509Certificate2 IntermediateWithKey { get; }
        public X509Certificate2 Intermediate { get; }
        public X509Certificate2 Leaf { get; }
        public string RootCrlUrl { get; }
        public string IntermediateCrlUrl { get; }

        public static HistoricalPki Create()
        {
            var id = Guid.NewGuid().ToString("N");
            var rootCrlUrl = $"https://rootca.revocation.test/{id}/root.crl";
            var intermediateCrlUrl = $"https://ca.revocation.test/{id}/intermediate.crl";

            using var rootKey = RSA.Create(2048);
            var rootReq = new CertificateRequest(
                $"CN=Test Historical Root CA {id}, O=Test Root, C=VN", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            var rootSki = new X509SubjectKeyIdentifierExtension(rootReq.PublicKey, false);
            rootReq.CertificateExtensions.Add(rootSki);
            var rootWithKey = rootReq.CreateSelfSigned(Now.AddDays(-2000), Now.AddDays(2000));

            using var intermediateKey = RSA.Create(2048);
            var intermediateReq = new CertificateRequest(
                $"CN=Test Historical Issuing CA {id}, O=Test CA, C=VN", intermediateKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            intermediateReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
            intermediateReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            var intermediateSki = new X509SubjectKeyIdentifierExtension(intermediateReq.PublicKey, false);
            intermediateReq.CertificateExtensions.Add(intermediateSki);
            intermediateReq.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(rootSki));
            intermediateReq.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(new[] { rootCrlUrl }));
            using var intermediatePublic = intermediateReq.Create(rootWithKey, Now.AddDays(-1500), Now.AddDays(1500), NewSerial());
            var intermediateWithKey = intermediatePublic.CopyWithPrivateKey(intermediateKey);

            using var leafKey = RSA.Create(2048);
            var leafReq = new CertificateRequest(
                "CN=CONG TY KIEM THU HOA DON LICH SU, OID.0.9.2342.19200300.100.1.1=MST:0100000001, C=VN",
                leafKey,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            leafReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
            leafReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
            leafReq.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(intermediateSki));
            leafReq.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(new[] { intermediateCrlUrl }));
            leafReq.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(
                new[] { $"http://127.0.0.1:1/{id}/ocsp" }, null));
            var leaf = leafReq.Create(intermediateWithKey, Now.AddDays(-400), Now.AddDays(-10), NewSerial());

            return new HistoricalPki(rootWithKey, intermediateWithKey, leaf, rootCrlUrl, intermediateCrlUrl);
        }

        public X509Certificate2 IssueLeafSignedBy(X509Certificate2 issuerWithKey)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest(
                "CN=CONG TY GIA MAO, OID.0.9.2342.19200300.100.1.1=MST:0100000002, C=VN", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(
                new[] { "https://internal.attacker.test/probe.crl" }));
            request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(
                new[] { "http://internal.attacker.test/ocsp" }, null));
            return request.Create(issuerWithKey, Now.AddDays(-400), Now.AddDays(-10), NewSerial());
        }

        public static X509Certificate2 CreateImpostorCa(X500DistinguishedName subject)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            return request.CreateSelfSigned(Now.AddDays(-2000), Now.AddDays(2000));
        }

        public X509Certificate2 IssueResponder(bool withOcspSigningEku)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest(
                $"CN=Test OCSP Responder {Guid.NewGuid():N}, O=Test CA, C=VN", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            if (withOcspSigningEku)
            {
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                    new OidCollection { new Oid("1.3.6.1.5.5.7.3.9") }, false));
            }

            using var cert = request.Create(IntermediateWithKey, Now.AddDays(-100), Now.AddDays(100), NewSerial());
            return cert.CopyWithPrivateKey(key);
        }

        public byte[] BuildIntermediateCrl(
            DateTimeOffset thisUpdate,
            DateTimeOffset nextUpdate,
            byte[]? revokedSerial = null,
            DateTimeOffset? revokedAt = null) =>
            BuildCrl(IntermediateWithKey, thisUpdate, nextUpdate, revokedSerial, revokedAt);

        public byte[] BuildRootCrl(
            DateTimeOffset thisUpdate,
            DateTimeOffset nextUpdate,
            byte[]? revokedSerial = null,
            DateTimeOffset? revokedAt = null) =>
            BuildCrl(RootWithKey, thisUpdate, nextUpdate, revokedSerial, revokedAt);

        public void Dispose()
        {
            RootWithKey.Dispose();
            Root.Dispose();
            IntermediateWithKey.Dispose();
            Intermediate.Dispose();
            Leaf.Dispose();
        }

        private static byte[] BuildCrl(
            X509Certificate2 issuer,
            DateTimeOffset thisUpdate,
            DateTimeOffset nextUpdate,
            byte[]? revokedSerial,
            DateTimeOffset? revokedAt)
        {
            var builder = new CertificateRevocationListBuilder();
            builder.AddEntry(NewSerial(), thisUpdate.AddDays(-3), X509RevocationReason.Superseded);
            if (revokedSerial is not null)
            {
                builder.AddEntry(revokedSerial, revokedAt ?? thisUpdate.AddDays(-1), X509RevocationReason.KeyCompromise);
            }

            return builder.Build(
                issuer,
                new BigInteger(Random.Shared.NextInt64(1, long.MaxValue)),
                nextUpdate,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1,
                thisUpdate);
        }

        private static byte[] NewSerial()
        {
            var serial = RandomNumberGenerator.GetBytes(16);
            serial[0] = (byte)((serial[0] & 0x7F) | 0x10);
            return serial;
        }
    }

    private enum OcspCertStatus
    {
        Good,
        Revoked,
        Unknown
    }

    private static class OcspResponses
    {
        public static byte[] Build(
            X509Certificate2 certificate,
            X509Certificate2 issuer,
            X509Certificate2 signerWithKey,
            OcspCertStatus status,
            DateTimeOffset? revokedAt,
            DateTimeOffset thisUpdate,
            DateTimeOffset? nextUpdate,
            bool embed = false)
        {
            var tbsWriter = new AsnWriter(AsnEncodingRules.DER);
            using (tbsWriter.PushSequence())
            {
                using (tbsWriter.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true)))
                {
                    tbsWriter.WriteEncodedValue(signerWithKey.SubjectName.RawData);
                }

                tbsWriter.WriteGeneralizedTime(thisUpdate, omitFractionalSeconds: true);
                using (tbsWriter.PushSequence())
                using (tbsWriter.PushSequence())
                {
                    using (tbsWriter.PushSequence())
                    {
                        using (tbsWriter.PushSequence())
                        {
                            tbsWriter.WriteObjectIdentifier("1.3.14.3.2.26");
                            tbsWriter.WriteNull();
                        }

                        tbsWriter.WriteOctetString(SHA1.HashData(issuer.SubjectName.RawData));
                        tbsWriter.WriteOctetString(SHA1.HashData(issuer.PublicKey.EncodedKeyValue.RawData));
                        tbsWriter.WriteInteger(certificate.SerialNumberBytes.Span);
                    }

                    switch (status)
                    {
                        case OcspCertStatus.Good:
                            tbsWriter.WriteNull(new Asn1Tag(TagClass.ContextSpecific, 0));
                            break;
                        case OcspCertStatus.Revoked:
                            using (tbsWriter.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true)))
                            {
                                tbsWriter.WriteGeneralizedTime(revokedAt!.Value, omitFractionalSeconds: true);
                                using (tbsWriter.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                                {
                                    tbsWriter.WriteEnumeratedValue(X509RevocationReason.KeyCompromise);
                                }
                            }

                            break;
                        default:
                            tbsWriter.WriteNull(new Asn1Tag(TagClass.ContextSpecific, 2));
                            break;
                    }

                    tbsWriter.WriteGeneralizedTime(thisUpdate, omitFractionalSeconds: true);
                    if (nextUpdate is { } next)
                    {
                        using (tbsWriter.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                        {
                            tbsWriter.WriteGeneralizedTime(next, omitFractionalSeconds: true);
                        }
                    }
                }
            }

            var tbs = tbsWriter.Encode();
            using var key = signerWithKey.GetRSAPrivateKey()!;
            var signature = key.SignData(tbs, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

            var basicWriter = new AsnWriter(AsnEncodingRules.DER);
            using (basicWriter.PushSequence())
            {
                basicWriter.WriteEncodedValue(tbs);
                using (basicWriter.PushSequence())
                {
                    basicWriter.WriteObjectIdentifier("1.2.840.113549.1.1.11");
                    basicWriter.WriteNull();
                }

                basicWriter.WriteBitString(signature);
                if (embed)
                {
                    using (basicWriter.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                    using (basicWriter.PushSequence())
                    {
                        basicWriter.WriteEncodedValue(signerWithKey.RawData);
                    }
                }
            }

            var responseWriter = new AsnWriter(AsnEncodingRules.DER);
            using (responseWriter.PushSequence())
            {
                responseWriter.WriteEnumeratedValue(OcspResponseStatusCode.Successful);
                using (responseWriter.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                using (responseWriter.PushSequence())
                {
                    responseWriter.WriteObjectIdentifier("1.3.6.1.5.5.7.48.1.1");
                    responseWriter.WriteOctetString(basicWriter.Encode());
                }
            }

            return responseWriter.Encode();
        }

        private enum OcspResponseStatusCode
        {
            Successful = 0
        }
    }
}
