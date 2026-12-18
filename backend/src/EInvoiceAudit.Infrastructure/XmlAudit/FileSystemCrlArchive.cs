using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public interface ICrlArchive
{
    IReadOnlyList<byte[]> Find(X500DistinguishedName issuer);

    void Store(X500DistinguishedName issuer, BigInteger crlNumber, byte[] crl);
}

public sealed class FileSystemCrlArchive : ICrlArchive
{
    public const int MaxCrlBytes = 1024 * 1024;

    private const string CrlPattern = "*.crl";

    private readonly string _pinnedPath;
    private readonly string _archivePath;
    private readonly ILogger<FileSystemCrlArchive> _logger;
    private readonly object _sync = new();
    private Dictionary<string, byte[]>? _crls;

    public FileSystemCrlArchive(IOptions<SignatureVerifierOptions> options, ILogger<FileSystemCrlArchive> logger)
    {
        _pinnedPath = options.Value.PinnedCrlsPath;
        _archivePath = options.Value.CrlArchivePath;
        _logger = logger;
    }

    public IReadOnlyList<byte[]> Find(X500DistinguishedName issuer)
    {
        lock (_sync)
        {
            return Load().Values.Where(crl => IsIssuedBy(crl, issuer)).ToList();
        }
    }

    public void Store(X500DistinguishedName issuer, BigInteger crlNumber, byte[] crl)
    {
        if (string.IsNullOrWhiteSpace(_archivePath) || crl.Length > MaxCrlBytes)
        {
            return;
        }

        var hash = Hash(crl);
        lock (_sync)
        {
            var crls = Load();
            if (crls.ContainsKey(hash))
            {
                return;
            }

            var issuerKey = Convert.ToHexString(SHA256.HashData(issuer.RawData))[..12];
            var name = string.Create(CultureInfo.InvariantCulture, $"{issuerKey}-{crlNumber}-{hash[..12]}.crl");
            var target = Path.Combine(_archivePath, name);
            var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(_archivePath);
                File.WriteAllBytes(temporary, crl);
                File.Move(temporary, target, overwrite: true);
                crls[hash] = crl;
                _logger.LogInformation("Archived CRL {Number} of {Issuer} as {File}.", crlNumber, issuer.Name, name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "CRL {Number} of {Issuer} could not be archived in '{Path}'.", crlNumber, issuer.Name, _archivePath);
            }
        }
    }

    private Dictionary<string, byte[]> Load()
    {
        if (_crls is not null)
        {
            return _crls;
        }

        var crls = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var path in new[] { _pinnedPath, _archivePath })
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                continue;
            }

            foreach (var file in new DirectoryInfo(path).EnumerateFiles(CrlPattern).Where(f => f.Length <= MaxCrlBytes))
            {
                try
                {
                    var crl = File.ReadAllBytes(file.FullName);
                    crls[Hash(crl)] = crl;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Skipping unreadable archived CRL '{File}'.", file.Name);
                }
            }
        }

        _crls = crls;
        return crls;
    }

    private static bool IsIssuedBy(byte[] data, X500DistinguishedName issuer) =>
        CrlDocument.TryParse(data, out var crl) && crl is not null && PkixAsn.NamesEqual(crl.Issuer.Span, issuer);

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
}
