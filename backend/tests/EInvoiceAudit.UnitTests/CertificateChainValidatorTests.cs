using System.Net;
using System.Net.Sockets;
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

/// <summary>
/// Issue #15: CA_CHAIN must never fail-open on certificate revocation.
/// Each test builds a real Root CA + leaf certificate whose CRL Distribution Point points at a
/// loopback HTTP server owned by the test, so OCSP/CRL behaviour is exercised end-to-end through
/// <see cref="X509Chain"/> without any dependency on external networks.
/// </summary>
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
    }

    [Fact]
    public void Online_Mode_With_Unreachable_Crl_Server_Should_Warn_Revocation_Unknown_Not_Pass()
    {
        // Reserve a free loopback port, then close it so the CRL Distribution Point refuses connections.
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
    public void Untrusted_Root_Should_Warn_Unverified_Offline_Not_Pass()
    {
        using var pki = TestPki.Create($"http://127.0.0.1:1/{Guid.NewGuid():N}/root.crl");
        using var otherPki = TestPki.Create($"http://127.0.0.1:1/{Guid.NewGuid():N}/root.crl");

        var result = CreateValidator(otherPki.Root, X509RevocationMode.NoCheck)
            .Validate(pki.Leaf, Array.Empty<X509Certificate2>(), DateTimeOffset.UtcNow.AddMinutes(-5));

        result.Status.Should().Be(AuditCheckStatus.WARNING);
        result.Details.Should().ContainKey("errorCode")
            .WhoseValue.Should().Be(CertificateChainValidator.OfflineErrorCode);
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

    /// <summary>Root CA (with private key, used to sign the CRL) + end-entity signing certificate.</summary>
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
            leafSerial[0] &= 0x7F; // positive serial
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

    /// <summary>Minimal loopback HTTP/1.1 server returning a DER CRL (no URL ACL / admin rights required).</summary>
    private sealed class LocalCrlServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private int _requestCount;

        private LocalCrlServer(TcpListener listener)
        {
            _listener = listener;
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            CrlUrl = $"http://127.0.0.1:{port}/{Guid.NewGuid():N}/root.crl";
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public string CrlUrl { get; }
        public byte[] CrlBytes { get; set; } = Array.Empty<byte>();
        public int RequestCount => Volatile.Read(ref _requestCount);

        public static LocalCrlServer Start()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return new LocalCrlServer(listener);
        }

        public static int GetFreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch (Exception) when (_cts.IsCancellationRequested)
                {
                    return;
                }
                catch (SocketException)
                {
                    return;
                }

                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var buffer = new byte[4096];
                    var request = new StringBuilder();
                    while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        var read = await stream.ReadAsync(buffer, _cts.Token);
                        if (read == 0)
                        {
                            return;
                        }

                        request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    }

                    Interlocked.Increment(ref _requestCount);
                    var body = CrlBytes;
                    var header = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: application/pkix-crl\r\n" +
                        $"Content-Length: {body.Length}\r\n" +
                        "Connection: close\r\n\r\n");
                    await stream.WriteAsync(header, _cts.Token);
                    await stream.WriteAsync(body, _cts.Token);
                    await stream.FlushAsync(_cts.Token);
                }
                catch (Exception) when (_cts.IsCancellationRequested)
                {
                }
                catch (IOException)
                {
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try
            {
                await _acceptLoop;
            }
            catch (OperationCanceledException)
            {
            }

            _cts.Dispose();
        }
    }
}
