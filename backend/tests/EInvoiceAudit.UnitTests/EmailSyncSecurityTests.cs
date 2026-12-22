using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Validators;
using EInvoiceAudit.Infrastructure.Email;
using EInvoiceAudit.Infrastructure.Security;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace EInvoiceAudit.UnitTests;

public class EmailSyncSecurityTests
{
    private const string AssociatedData = "email_sync_configs:a:b:password";

    private static AesGcmSecretProtector NewProtector(string? key = null) =>
        new(new EmailCredentialOptions { Key = key ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) });

    [Fact]
    public void Protected_Password_Should_Round_Trip_And_Never_Repeat()
    {
        var protector = NewProtector();
        const string password = "abcd efgh ijkl mnop";

        var first = protector.Protect(password, AssociatedData);
        var second = protector.Protect(password, AssociatedData);

        protector.State.Should().Be(SecretProtectorState.READY);
        first.Ciphertext.Should().NotBe(second.Ciphertext).And.NotContain(password);
        first.KeyId.Should().Be(protector.KeyId).And.MatchRegex("^k1-[0-9a-f]{16}$");
        protector.TryUnprotect(first, AssociatedData, out var plain).Should().BeTrue();
        plain.Should().Be(password);
        protector.TryUnprotect(second, AssociatedData, out plain).Should().BeTrue();
        plain.Should().Be(password);
    }

    [Fact]
    public void Any_Changed_Byte_Should_Be_Rejected()
    {
        var protector = NewProtector();
        var secret = protector.Protect("mat-khau", AssociatedData);
        var payload = Convert.FromBase64String(secret.Ciphertext[3..]);

        for (var i = 0; i < payload.Length; i++)
        {
            var tampered = (byte[])payload.Clone();
            tampered[i] ^= 0x01;
            protector.TryUnprotect(secret with { Ciphertext = "v1." + Convert.ToBase64String(tampered) }, AssociatedData, out _)
                .Should().BeFalse($"byte {i} was changed");
        }

        protector.TryUnprotect(secret with { Ciphertext = "v1." + Convert.ToBase64String(payload[..^1]) }, AssociatedData, out _).Should().BeFalse();
        protector.TryUnprotect(secret with { Ciphertext = "v1.khong-phai-base64" }, AssociatedData, out _).Should().BeFalse();
        protector.TryUnprotect(secret with { Ciphertext = "v1." }, AssociatedData, out _).Should().BeFalse();
        protector.TryUnprotect(secret with { Ciphertext = secret.Ciphertext[3..] }, AssociatedData, out _).Should().BeFalse();
    }

    [Fact]
    public void Wrong_Key_Or_Other_Row_Should_Not_Decrypt()
    {
        var protector = NewProtector();
        var secret = protector.Protect("mat-khau", AssociatedData);
        var otherKey = NewProtector();

        protector.TryUnprotect(secret, "email_sync_configs:a:c:password", out _).Should().BeFalse();
        otherKey.TryUnprotect(secret, AssociatedData, out _).Should().BeFalse();
        otherKey.TryUnprotect(secret with { KeyId = otherKey.KeyId! }, AssociatedData, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(null, SecretProtectorState.KEY_MISSING)]
    [InlineData("", SecretProtectorState.KEY_MISSING)]
    [InlineData("   ", SecretProtectorState.KEY_MISSING)]
    [InlineData("change_me_email_credential_key", SecretProtectorState.KEY_INVALID)]
    [InlineData("khong phai base64!", SecretProtectorState.KEY_INVALID)]
    [InlineData("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHg==", SecretProtectorState.KEY_INVALID)]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", SecretProtectorState.KEY_INVALID)]
    [InlineData("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=", SecretProtectorState.READY)]
    public void Key_Should_Be_32_Random_Looking_Bytes_In_Base64(string? key, SecretProtectorState expected)
    {
        var protector = new AesGcmSecretProtector(new EmailCredentialOptions { Key = key });

        protector.State.Should().Be(expected);
        if (expected != SecretProtectorState.READY)
        {
            protector.KeyId.Should().BeNull();
            protector.Invoking(p => p.Protect("x", AssociatedData)).Should().Throw<InvalidOperationException>();
            protector.TryUnprotect(new ProtectedSecret("v1.AAAA", "k1-0000000000000000"), AssociatedData, out _).Should().BeFalse();
        }
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.10.0.5")]
    [InlineData("0.0.0.0")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.10")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("198.18.0.1")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("2002:0a00:0001::1")]
    [InlineData("64:ff9b::a00:1")]
    public void Internal_Addresses_Should_Be_Blocked(string address) =>
        NetworkAddressPolicy.IsPublic(IPAddress.Parse(address)).Should().BeFalse();

    [Theory]
    [InlineData("142.250.4.108")]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("2404:6800:4003:c00::6c")]
    [InlineData("::ffff:8.8.8.8")]
    public void Public_Addresses_Should_Be_Allowed(string address) =>
        NetworkAddressPolicy.IsPublic(IPAddress.Parse(address)).Should().BeTrue();

    [Theory]
    [InlineData("imap.gmail.com", true)]
    [InlineData("mail.cong-ty.vn", true)]
    [InlineData("IMAP.GMAIL.COM", true)]
    [InlineData("203.0.113.10", true)]
    [InlineData("", false)]
    [InlineData("imap.gmail.com/inbox", false)]
    [InlineData("imaps://imap.gmail.com", false)]
    [InlineData("imap gmail.com", false)]
    [InlineData("-imap.gmail.com", false)]
    [InlineData("imap..gmail.com", false)]
    [InlineData("user@imap.gmail.com", false)]
    public void Host_Should_Be_A_Bare_Name_Or_Address(string host, bool valid) =>
        ImapConnectionFieldsValidator.IsHostName(host).Should().Be(valid);

    [Fact]
    public void Settings_Validator_Should_Reject_Bad_Values()
    {
        var validator = new UpdateEmailSyncConfigRequestValidator();
        var ok = new UpdateEmailSyncConfigRequest("imap.gmail.com", 993, "a@gmail.com", "abcd efgh ijkl mnop", "INBOX", new DateOnly(2026, 12, 1), 30, true);

        validator.Validate(ok).IsValid.Should().BeTrue();
        validator.Validate(ok with { Port = 0 }).IsValid.Should().BeFalse();
        validator.Validate(ok with { Port = 65536 }).IsValid.Should().BeFalse();
        validator.Validate(ok with { Username = " " }).IsValid.Should().BeFalse();
        validator.Validate(ok with { Username = "a\r\nb" }).IsValid.Should().BeFalse();
        validator.Validate(ok with { Password = "abc\r\nA1 LOGOUT" }).IsValid.Should().BeFalse();
        validator.Validate(ok with { Password = new string('x', 257) }).IsValid.Should().BeFalse();
        validator.Validate(ok with { Folder = "INBOX\0" }).IsValid.Should().BeFalse();
        validator.Validate(ok with { IntervalMinutes = 4 }).IsValid.Should().BeFalse();
        validator.Validate(ok with { IntervalMinutes = 1441 }).IsValid.Should().BeFalse();
        validator.Validate(ok with { SyncFromDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)) }).IsValid.Should().BeFalse();
        validator.Validate(ok with { SyncFromDate = null }).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("127.0.0.1", null)]
    [InlineData("[::1]", null)]
    [InlineData("imap.noi-bo.test", "10.0.0.5")]
    [InlineData("imap.lan-tron.test", "142.250.4.108,192.168.1.2")]
    public async Task Internal_Mail_Servers_Should_Be_Refused_Before_Connecting(string host, string? resolvedTo)
    {
        var resolved = false;
        var client = new MailKitImapMailboxClient(
            new EmailSyncOptions(),
            NullLogger<MailKitImapMailboxClient>.Instance,
            (_, _) =>
            {
                resolved = true;
                return Task.FromResult(resolvedTo!.Split(',').Select(IPAddress.Parse).ToArray());
            });

        var result = await client.TestConnectionAsync(new ImapConnectionSettings(host, 993, "a", "b", "INBOX"));

        result.Failure.Should().Be(ImapFailure.HOST_NOT_ALLOWED);
        resolved.Should().Be(resolvedTo is not null);
    }

    [Fact]
    public async Task Unknown_Host_And_Closed_Port_Should_Be_Connection_Failures()
    {
        var unknown = new MailKitImapMailboxClient(new EmailSyncOptions(), NullLogger<MailKitImapMailboxClient>.Instance,
            (_, _) => Task.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound)));
        (await unknown.TestConnectionAsync(new ImapConnectionSettings("khong-ton-tai.test", 993, "a", "b", "INBOX")))
            .Failure.Should().Be(ImapFailure.CONNECTION_FAILED);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var closed = new MailKitImapMailboxClient(new EmailSyncOptions { AllowPrivateHosts = true, ConnectTimeoutSeconds = 2 }, NullLogger<MailKitImapMailboxClient>.Instance);
        (await closed.TestConnectionAsync(new ImapConnectionSettings("127.0.0.1", port, "a", "b", "INBOX")))
            .Failure.Should().Be(ImapFailure.CONNECTION_FAILED);
    }

    [Fact]
    public async Task Untrusted_Certificate_Should_Stop_Before_Sending_The_Password()
    {
        using var serverCert = CreateSelfSigned("localhost");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = new MemoryStream();
        var server = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync();
            using var ssl = new SslStream(tcp.GetStream());
            try
            {
                await ssl.AuthenticateAsServerAsync(serverCert);
                await ssl.WriteAsync(Encoding.ASCII.GetBytes("* OK IMAP4rev1 ready\r\n"));
                await ssl.CopyToAsync(received);
            }
            catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
            {
            }
        });

        try
        {
            var client = new MailKitImapMailboxClient(new EmailSyncOptions { AllowPrivateHosts = true, ConnectTimeoutSeconds = 5 }, NullLogger<MailKitImapMailboxClient>.Instance);
            var result = await client.TestConnectionAsync(new ImapConnectionSettings("localhost", port, "ke-toan", "mat-khau-bi-mat", "INBOX"));

            result.Failure.Should().Be(ImapFailure.CERTIFICATE_INVALID);
            await server.WaitAsync(TimeSpan.FromSeconds(10));
            Encoding.ASCII.GetString(received.ToArray()).Should().NotContain("mat-khau-bi-mat");
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Extra_Root_Should_Only_Fix_A_Missing_Issuer()
    {
        using var root = CreateCa("QA Mail Root");
        using var leaf = CreateLeaf(root, "mail.noi-bo.test");
        using var stranger = CreateCa("Other Root");
        var roots = new X509Certificate2Collection { new X509Certificate2(root.Export(X509ContentType.Cert)) };

        ImapCertificatePolicy.IsTrusted(leaf, null, SslPolicyErrors.None, new X509Certificate2Collection()).Should().BeTrue();
        ImapCertificatePolicy.IsTrusted(leaf, null, SslPolicyErrors.RemoteCertificateChainErrors, new X509Certificate2Collection()).Should().BeFalse();
        ImapCertificatePolicy.IsTrusted(leaf, null, SslPolicyErrors.RemoteCertificateChainErrors, roots).Should().BeTrue();
        ImapCertificatePolicy.IsTrusted(leaf, null, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch, roots).Should().BeFalse();
        ImapCertificatePolicy.IsTrusted(leaf, null, SslPolicyErrors.RemoteCertificateNotAvailable, roots).Should().BeFalse();
        ImapCertificatePolicy.IsTrusted(leaf, null, SslPolicyErrors.RemoteCertificateChainErrors,
            new X509Certificate2Collection { new X509Certificate2(stranger.Export(X509ContentType.Cert)) }).Should().BeFalse();
    }

    private static X509Certificate2 CreateSelfSigned(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(name);
        request.CertificateExtensions.Add(san.Build());
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return new X509Certificate2(cert.Export(X509ContentType.Pfx));
    }

    private static X509Certificate2 CreateCa(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(365));
        return new X509Certificate2(cert.Export(X509ContentType.Pfx));
    }

    private static X509Certificate2 CreateLeaf(X509Certificate2 issuer, string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(name);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        return request.Create(issuer, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), RandomNumberGenerator.GetBytes(16));
    }
}
