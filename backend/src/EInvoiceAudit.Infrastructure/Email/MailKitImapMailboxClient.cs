using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using EInvoiceAudit.Application.Common.Interfaces;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using Microsoft.Extensions.Logging;

namespace EInvoiceAudit.Infrastructure.Email;

public sealed class MailKitImapMailboxClient : IImapMailboxClient
{
    private readonly EmailSyncOptions _options;
    private readonly X509Certificate2Collection _extraRoots;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
    private readonly ILogger<MailKitImapMailboxClient> _logger;

    public MailKitImapMailboxClient(EmailSyncOptions options, ILogger<MailKitImapMailboxClient> logger)
        : this(options, logger, Dns.GetHostAddressesAsync)
    {
    }

    public MailKitImapMailboxClient(
        EmailSyncOptions options,
        ILogger<MailKitImapMailboxClient> logger,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve)
    {
        _options = options;
        _logger = logger;
        _resolve = resolve;
        _extraRoots = ImapCertificatePolicy.LoadExtraRoots(options.ExtraCaPath);
    }

    public async Task<ImapConnectionTestResult> TestConnectionAsync(
        ImapConnectionSettings settings,
        CancellationToken cancellationToken = default)
    {
        var failure = ImapFailure.NONE;
        int? count = null;
        try
        {
            using var client = await ConnectAsync(settings, cancellationToken);
            var folder = await client.GetFolderAsync(settings.Folder, cancellationToken);
            await folder.OpenAsync(FolderAccess.ReadOnly, cancellationToken);
            count = folder.Count;
            await client.DisconnectAsync(true, cancellationToken);
        }
        catch (ImapConnectionException ex)
        {
            failure = ex.Failure;
            _logger.LogWarning("IMAP connection test to {Host}:{Port} failed: {Failure}.", settings.Host, settings.Port, failure);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            failure = Classify(ex);
            _logger.LogWarning(
                "IMAP connection test to {Host}:{Port} failed: {Failure} ({ExceptionType}).",
                settings.Host,
                settings.Port,
                failure,
                ex.GetType().Name);
        }

        return new ImapConnectionTestResult(failure, count);
    }

    public async Task<IImapMailboxSession> OpenSessionAsync(
        ImapConnectionSettings settings,
        CancellationToken cancellationToken = default)
    {
        ImapClient? client = null;
        try
        {
            client = await ConnectAsync(settings, cancellationToken);
            var folder = await client.GetFolderAsync(settings.Folder, cancellationToken);
            await folder.OpenAsync(FolderAccess.ReadOnly, cancellationToken);
            return new Session(client, folder, settings, _logger);
        }
        catch (ImapConnectionException ex)
        {
            client?.Dispose();
            _logger.LogWarning("IMAP session to {Host}:{Port} failed: {Failure}.", settings.Host, settings.Port, ex.Failure);
            throw new ImapSessionException(ex.Failure);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            client?.Dispose();
            var failure = Classify(ex);
            _logger.LogWarning("IMAP session to {Host}:{Port} failed: {Failure} ({ExceptionType}).", settings.Host, settings.Port, failure, ex.GetType().Name);
            throw new ImapSessionException(failure);
        }
    }

    private async Task<ImapClient> ConnectAsync(ImapConnectionSettings settings, CancellationToken cancellationToken)
    {
        var address = await ResolveAsync(settings.Host, cancellationToken);
        using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.ConnectTimeoutSeconds)));

        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        var client = new ImapClient
        {
            Timeout = (int)TimeSpan.FromSeconds(Math.Max(1, _options.OperationTimeoutSeconds)).TotalMilliseconds,
            CheckCertificateRevocation = true,
            ServerCertificateValidationCallback = (_, certificate, chain, errors) =>
                ImapCertificatePolicy.IsTrusted(certificate, chain, errors, _extraRoots)
        };

        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, settings.Port), connectTimeout.Token);
            await client.ConnectAsync(socket, settings.Host, settings.Port, SecureSocketOptions.SslOnConnect, connectTimeout.Token);
            client.AuthenticationMechanisms.Remove("XOAUTH2");
            await client.AuthenticateAsync(settings.Username, settings.Password, cancellationToken);
            return client;
        }
        catch
        {
            client.Dispose();
            socket.Dispose();
            throw;
        }
    }

    private async Task<IPAddress> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        IPAddress[] addresses;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal))
        {
            addresses = new[] { literal };
        }
        else
        {
            try
            {
                addresses = await _resolve(host, cancellationToken);
            }
            catch (SocketException)
            {
                throw new ImapConnectionException(ImapFailure.CONNECTION_FAILED);
            }
        }

        if (addresses.Length == 0)
        {
            throw new ImapConnectionException(ImapFailure.CONNECTION_FAILED);
        }

        if (!_options.AllowPrivateHosts && addresses.Any(address => !NetworkAddressPolicy.IsPublic(address)))
        {
            throw new ImapConnectionException(ImapFailure.HOST_NOT_ALLOWED);
        }

        return addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses[0];
    }

    private static ImapFailure Classify(Exception exception) => exception switch
    {
        AuthenticationException => ImapFailure.AUTHENTICATION_FAILED,
        SslHandshakeException => ImapFailure.CERTIFICATE_INVALID,
        FolderNotFoundException => ImapFailure.FOLDER_NOT_FOUND,
        _ => ImapFailure.CONNECTION_FAILED
    };

    private sealed class Session : IImapMailboxSession
    {
        private readonly ImapClient _client;
        private readonly IMailFolder _folder;
        private readonly ImapConnectionSettings _settings;
        private readonly ILogger _logger;

        public Session(ImapClient client, IMailFolder folder, ImapConnectionSettings settings, ILogger logger)
        {
            _client = client;
            _folder = folder;
            _settings = settings;
            _logger = logger;
        }

        public long UidValidity => _folder.UidValidity;

        public async Task<IReadOnlyList<ImapMessageInfo>> ListSinceAsync(DateOnly since, CancellationToken cancellationToken = default)
        {
            try
            {
                var uids = await _folder.SearchAsync(SearchQuery.DeliveredAfter(since.ToDateTime(TimeOnly.MinValue)), cancellationToken);
                if (uids.Count == 0)
                {
                    return Array.Empty<ImapMessageInfo>();
                }

                var summaries = await _folder.FetchAsync(
                    uids,
                    MessageSummaryItems.UniqueId | MessageSummaryItems.Size | MessageSummaryItems.Envelope,
                    cancellationToken);
                return summaries
                    .Select(s => new ImapMessageInfo(
                        s.UniqueId.Id,
                        s.Size ?? 0,
                        s.Envelope?.MessageId,
                        s.Envelope?.From.Mailboxes.FirstOrDefault()?.Address,
                        s.Envelope?.Subject,
                        s.Envelope?.Date))
                    .ToList();
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw Fail(ex);
            }
        }

        public async Task<byte[]> FetchRawAsync(long uid, long maxBytes, CancellationToken cancellationToken = default)
        {
            try
            {
                await using var source = await _folder.GetStreamAsync(new UniqueId((uint)uid), string.Empty, cancellationToken);
                using var buffer = new MemoryStream();
                var chunk = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(chunk, cancellationToken)) > 0)
                {
                    if (buffer.Length + read > maxBytes)
                    {
                        throw new InvalidDataException("The message is larger than allowed.");
                    }

                    buffer.Write(chunk, 0, read);
                }

                return buffer.ToArray();
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw Fail(ex);
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (_client.IsConnected)
                {
                    await _client.DisconnectAsync(true);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug("IMAP disconnect from {Host} failed ({ExceptionType}).", _settings.Host, ex.GetType().Name);
            }
            finally
            {
                _client.Dispose();
            }
        }

        private ImapSessionException Fail(Exception ex)
        {
            var failure = Classify(ex);
            _logger.LogWarning("IMAP session to {Host}:{Port} failed: {Failure} ({ExceptionType}).", _settings.Host, _settings.Port, failure, ex.GetType().Name);
            return new ImapSessionException(failure);
        }
    }

    private sealed class ImapConnectionException : Exception
    {
        public ImapConnectionException(ImapFailure failure)
            : base(failure.ToString())
        {
            Failure = failure;
        }

        public ImapFailure Failure { get; }
    }
}
