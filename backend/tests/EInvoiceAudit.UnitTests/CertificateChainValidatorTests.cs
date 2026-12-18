using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Infrastructure.XmlAudit;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

public sealed class CertificateChainValidatorTests
{
    [Fact]
    public async Task Online_Mode_With_Reachable_Crl_And_Good_Certificate_Should_Pass_With_Revocation_Verified()
    {
        await using var crlServer = LocalCrlServer.Start();
        using var pki = TestPki.Create(crlServer.CrlUrl);
        crlServer.CrlBytes = pki.BuildCrl(revokedSerial: null);

        var result = CreateValidator(pki.Root, X509RevocationMode.Online)
            .Validate(pki.Leaf, Array.Empty<X509Certificate2>(), DateTimeOffset.UtcNow.AddMinutes(-5));

        result.Status.Should().Be(AuditCheckStatus.PASS);
        result.Details.Should().ContainKey("revocationCheck")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationCheckVerified);
        result.Details.Should().ContainKey("revocationMode").WhoseValue.Should().Be("Online");
        result.Details.Should().NotContainKey("errorCode");
        crlServer.RequestCount.Should().BeGreaterThan(0, "the chain engine must actually download the CRL");
    }

    [Fact]
    public async Task Online_Mode_With_Revoked_Certificate_Should_Fail_With_Cert_Revoked_Code()
    {
        await using var crlServer = LocalCrlServer.Start();
        using var pki = TestPki.Create(crlServer.CrlUrl);
        crlServer.CrlBytes = pki.BuildCrl(revokedSerial: pki.LeafSerial);

        var result = CreateValidator(pki.Root, X509RevocationMode.Online)
            .Validate(pki.Leaf, Array.Empty<X509Certificate2>(), DateTimeOffset.UtcNow.AddMinutes(-5));

        result.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.RevokedErrorCode);
        result.Details.Should().ContainKey("revocationCheck")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationCheckRevoked);
        result.Details.Should().ContainKey("chainStatus").WhoseValue.Should().Contain("Revoked");
        result.Details.Should().ContainKey("revocationSource").WhoseValue.Should().Be(RevocationSources.Crl);
        result.Details.Should().ContainKey("revocationReason").WhoseValue.Should().Be(nameof(X509RevocationReason.KeyCompromise));
    }

    [Fact]
    public async Task Online_Mode_With_Certificate_Revoked_After_Signing_Should_Warn_Not_Fail()
    {
        await using var crlServer = LocalCrlServer.Start();
        using var pki = TestPki.Create(crlServer.CrlUrl);
        crlServer.CrlBytes = pki.BuildCrl(revokedSerial: pki.LeafSerial);

        var result = CreateValidator(pki.Root, X509RevocationMode.Online)
            .Validate(pki.Leaf, Array.Empty<X509Certificate2>(), DateTimeOffset.UtcNow.AddHours(-3));

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.RevokedAfterSigningErrorCode);
        result.Details.Should().ContainKey("revocationCheck")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationCheckRevokedAfterSigning);
        result.Details.Should().ContainKey("revocationSource").WhoseValue.Should().Be(RevocationSources.Crl);
        result.Details.Should().ContainKey("revocationDateUtc");
    }

    [Fact]
    public void Online_Mode_With_Unreachable_Crl_Server_Should_Warn_Revocation_Unknown_Not_Pass()
    {
        var deadUrl = $"http://127.0.0.1:{LocalCrlServer.GetFreePort()}/{Guid.NewGuid():N}/root.crl";
        using var pki = TestPki.Create(deadUrl);

        var result = CreateValidator(pki.Root, X509RevocationMode.Online)
            .Validate(pki.Leaf, Array.Empty<X509Certificate2>(), DateTimeOffset.UtcNow.AddMinutes(-5));

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationUnknownErrorCode);
        result.Details.Should().ContainKey("revocationCheck")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationCheckUnavailable);
    }

    [Fact]
    public void NoCheck_Mode_With_Trusted_Chain_Should_Warn_Revocation_Not_Checked_Never_Pass()
    {
        using var pki = TestPki.Create($"http://127.0.0.1:1/{Guid.NewGuid():N}/root.crl");

        var result = CreateValidator(pki.Root, X509RevocationMode.NoCheck)
            .Validate(pki.Leaf, Array.Empty<X509Certificate2>(), DateTimeOffset.UtcNow.AddMinutes(-5));

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationNotCheckedErrorCode);
        result.Details.Should().ContainKey("revocationCheck")
            .WhoseValue.Should().Be(CertificateChainValidator.RevocationCheckDisabled);
        result.Details.Should().ContainKey("revocationMode").WhoseValue.Should().Be("NoCheck");
    }

    [Fact]
    public void Issuer_Missing_From_The_Store_Should_Warn_Unknown_Issuer_Not_Pass()
    {
        using var pki = TestPki.Create($"http://127.0.0.1:1/{Guid.NewGuid():N}/root.crl");
        using var otherPki = TestPki.Create($"http://127.0.0.1:1/{Guid.NewGuid():N}/root.crl");

        var result = CreateValidator(otherPki.Root, X509RevocationMode.NoCheck)
            .Validate(pki.Leaf, Array.Empty<X509Certificate2>(), DateTimeOffset.UtcNow.AddMinutes(-5));

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.UnknownIssuerErrorCode);
    }

    [Fact]
    public void Signing_Outside_Certificate_Validity_Should_Fail_Chain_Invalid()
    {
        using var pki = TestPki.Create($"http://127.0.0.1:1/{Guid.NewGuid():N}/root.crl");

        var result = CreateValidator(pki.Root, X509RevocationMode.NoCheck)
            .Validate(pki.Leaf, Array.Empty<X509Certificate2>(), pki.Leaf.NotAfter.ToUniversalTime().AddDays(10));

        result.Status.Should().Be(AuditCheckStatus.FAIL);
        result.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.InvalidErrorCode);
    }

    private static CertificateChainValidator CreateValidator(X509Certificate2 trustedRoot, X509RevocationMode mode)
    {
        var options = Options.Create(new SignatureVerifierOptions
        {
            VnCaCertsPath = "in-memory",
            RevocationMode = mode,
            RevocationTimeoutSeconds = 5,
            DisableCertificateDownloads = true
        });

        return new CertificateChainValidator(
            new SingleRootTrustStore(trustedRoot),
            options,
            NullLogger<CertificateChainValidator>.Instance);
    }

    private sealed class SingleRootTrustStore : ITrustedCaStore
    {
        private readonly IReadOnlyList<X509Certificate2> _roots;

        public SingleRootTrustStore(X509Certificate2 root) => _roots = new[] { root };

        public string SourcePath => "in-memory-test-ca";
        public IReadOnlyList<X509Certificate2> GetRoots() => _roots;
        public IReadOnlyList<X509Certificate2> GetIntermediates() => Array.Empty<X509Certificate2>();
    }

    private sealed class TestPki : IDisposable
    {
        private TestPki(X509Certificate2 rootWithKey, X509Certificate2 root, X509Certificate2 leaf, byte[] leafSerial)
        {
            RootWithKey = rootWithKey;
            Root = root;
            Leaf = leaf;
            LeafSerial = leafSerial;
        }

        public X509Certificate2 RootWithKey { get; }
        public X509Certificate2 Root { get; }
        public X509Certificate2 Leaf { get; }
        public byte[] LeafSerial { get; }

        public static TestPki Create(string crlUrl)
        {
            var notBefore = DateTimeOffset.UtcNow.AddDays(-30);
            var notAfter = DateTimeOffset.UtcNow.AddDays(365);

            using var rootKey = RSA.Create(2048);
            var rootReq = new CertificateRequest(
                $"CN=Test VN Revocation Root CA {Guid.NewGuid():N}, O=Test CA, C=VN",
                rootKey,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(
                X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            var rootSki = new X509SubjectKeyIdentifierExtension(rootReq.PublicKey, false);
            rootReq.CertificateExtensions.Add(rootSki);
            var rootWithKey = rootReq.CreateSelfSigned(notBefore, notAfter);
            var rootPublic = new X509Certificate2(rootWithKey.Export(X509ContentType.Cert));

            using var leafKey = RSA.Create(2048);
            var leafReq = new CertificateRequest(
                "CN=CONG TY TNHH KIEM THU THU HOI, OID.0.9.2342.19200300.100.1.1=MST:0100000000, C=VN",
                leafKey,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            leafReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
            leafReq.CertificateExtensions.Add(new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
            leafReq.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(rootSki));
            leafReq.CertificateExtensions.Add(
                CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(new[] { crlUrl }));

            var leafSerial = RandomNumberGenerator.GetBytes(16);
            leafSerial[0] &= 0x7F;
            var leaf = leafReq.Create(rootWithKey, notBefore.AddDays(1), notAfter.AddDays(-1), leafSerial);

            return new TestPki(rootWithKey, rootPublic, leaf, leafSerial);
        }

        public byte[] BuildCrl(byte[]? revokedSerial)
        {
            var builder = new CertificateRevocationListBuilder();
            if (revokedSerial is not null)
            {
                builder.AddEntry(
                    revokedSerial,
                    DateTimeOffset.UtcNow.AddHours(-2),
                    X509RevocationReason.KeyCompromise);
            }

            return builder.Build(
                RootWithKey,
                new BigInteger(Random.Shared.NextInt64(1, long.MaxValue)),
                DateTimeOffset.UtcNow.AddDays(7),
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1,
                DateTimeOffset.UtcNow.AddHours(-1));
        }

        public void Dispose()
        {
            RootWithKey.Dispose();
            Root.Dispose();
            Leaf.Dispose();
        }
    }
}
