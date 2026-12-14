using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public interface IRevocationDataSource
{
    byte[]? GetCrl(Uri uri, TimeSpan timeout);

    byte[]? PostOcsp(Uri uri, byte[] request, TimeSpan timeout);
}

public sealed class HttpRevocationDataSource : IRevocationDataSource, IDisposable
{
    public const long MaxResponseBytes = 32L * 1024 * 1024;

    private static readonly TimeSpan CrlCacheDuration = TimeSpan.FromMinutes(15);

    private readonly HttpClient _client;
    private readonly MemoryCache _crlCache = new(new MemoryCacheOptions { SizeLimit = 256L * 1024 * 1024 });
    private readonly ConcurrentDictionary<string, object> _crlLocks = new(StringComparer.Ordinal);
    private readonly ILogger<HttpRevocationDataSource> _logger;

    public HttpRevocationDataSource(ILogger<HttpRevocationDataSource> logger)
    {
        _logger = logger;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 3,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = ConnectToFirstReachableAddressAsync
        };
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("EInvoiceAudit-RevocationClient", "1.0"));
    }

    public byte[]? GetCrl(Uri uri, TimeSpan timeout)
    {
        if (!IsSupportedScheme(uri))
        {
            return null;
        }

        var key = uri.AbsoluteUri;
        if (_crlCache.TryGetValue(key, out byte[]? cached) && cached is not null)
        {
            return cached;
        }

        lock (_crlLocks.GetOrAdd(key, _ => new object()))
        {
            if (_crlCache.TryGetValue(key, out cached) && cached is not null)
            {
                return cached;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            var data = Send(request, timeout);
            if (data is not null)
            {
                _crlCache.Set(key, data, new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = CrlCacheDuration,
                    Size = data.Length
                });
            }

            return data;
        }
    }

    public byte[]? PostOcsp(Uri uri, byte[] request, TimeSpan timeout)
    {
        if (!IsSupportedScheme(uri))
        {
            return null;
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new ByteArrayContent(request)
        };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/ocsp-request");
        return Send(message, timeout);
    }

    public void Dispose()
    {
        _client.Dispose();
        _crlCache.Dispose();
    }

    private byte[]? Send(HttpRequestMessage request, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            using var response = _client.Send(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogInformation(
                    "Revocation endpoint {Uri} answered HTTP {StatusCode}.", request.RequestUri, (int)response.StatusCode);
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaxResponseBytes)
            {
                return null;
            }

            using var stream = response.Content.ReadAsStream(cts.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
                cts.Token.ThrowIfCancellationRequested();
            }

            return buffer.ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or SocketException)
        {
            _logger.LogInformation("Revocation endpoint {Uri} is unreachable: {Error}", request.RequestUri, ex.Message);
            return null;
        }
    }

    private static bool IsSupportedScheme(Uri uri) =>
        uri.IsAbsoluteUri &&
        (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));

    private static async ValueTask<Stream> ConnectToFirstReachableAddressAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = IPAddress.TryParse(endpoint.Host, out var literal)
            ? new[] { literal }
            : await Dns.GetHostAddressesAsync(endpoint.Host, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        using var race = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = addresses
            .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .Select(a => ConnectAsync(new IPEndPoint(a, endpoint.Port), race.Token))
            .ToList();
        Exception? lastError = null;
        while (pending.Count > 0)
        {
            var completed = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(completed);
            if (completed.IsCompletedSuccessfully)
            {
                race.Cancel();
                foreach (var loser in pending)
                {
                    _ = loser.ContinueWith(
                        t => t.Result.Dispose(),
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnRanToCompletion,
                        TaskScheduler.Default);
                }

                return new NetworkStream(completed.Result, ownsSocket: true);
            }

            lastError = completed.Exception?.GetBaseException() ?? lastError;
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw lastError ?? new SocketException((int)SocketError.HostUnreachable);
    }

    private static async Task<Socket> ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
