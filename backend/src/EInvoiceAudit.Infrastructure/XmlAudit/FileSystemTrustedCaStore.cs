using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public interface ITrustedCaStore
{
    string SourcePath { get; }
    IReadOnlyList<X509Certificate2> GetRoots();
    IReadOnlyList<X509Certificate2> GetIntermediates();
}

public sealed class FileSystemTrustedCaStore : ITrustedCaStore
{
    public static readonly IReadOnlySet<string> SupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".cer", ".crt", ".pem", ".der", ".p7b", ".p7c"
    };

    private const string PemCertificateHeader = "-----BEGIN CERTIFICATE-----";
    private const string PemPkcs7Header = "-----BEGIN PKCS7-----";
    private const string PemPkcs7Footer = "-----END PKCS7-----";

    public const string VnCaStoreName = "VN CA";
    public const string CqtCaStoreName = "CQT CA";

    private readonly ILogger<FileSystemTrustedCaStore> _logger;
    private readonly string _storeName;
    private readonly Lazy<(List<X509Certificate2> Roots, List<X509Certificate2> Intermediates)> _certificates;

    public FileSystemTrustedCaStore(IOptions<SignatureVerifierOptions> options, ILogger<FileSystemTrustedCaStore> logger)
        : this(options.Value.VnCaCertsPath, VnCaStoreName, logger)
    {
    }

    public FileSystemTrustedCaStore(string sourcePath, string storeName, ILogger<FileSystemTrustedCaStore> logger)
    {
        _logger = logger;
        _storeName = storeName;
        SourcePath = Path.GetFullPath(sourcePath);
        _certificates = new Lazy<(List<X509Certificate2>, List<X509Certificate2>)>(Load, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public string SourcePath { get; }

    public IReadOnlyList<X509Certificate2> GetRoots() => _certificates.Value.Roots;

    public IReadOnlyList<X509Certificate2> GetIntermediates() => _certificates.Value.Intermediates;

    public static X509Certificate2Collection ReadCertificates(byte[] bytes)
    {
        var collection = new X509Certificate2Collection();
        var text = Encoding.ASCII.GetString(bytes);

        if (text.Contains(PemPkcs7Header, StringComparison.Ordinal))
        {
            foreach (var der in ExtractPemPkcs7Blocks(text))
            {
                collection.Import(der);
            }
        }

        if (text.Contains(PemCertificateHeader, StringComparison.Ordinal))
        {
            collection.ImportFromPem(text);
        }

        if (collection.Count == 0)
        {
            collection.Import(bytes);
        }

        return collection;
    }

    public static bool IsSelfSigned(X509Certificate2 certificate) =>
        certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData);

    public static bool IsCertificateAuthority(X509Certificate2 certificate) =>
        certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(bc => bc.CertificateAuthority);

    private static IEnumerable<byte[]> ExtractPemPkcs7Blocks(string text)
    {
        var searchFrom = 0;
        while (true)
        {
            var start = text.IndexOf(PemPkcs7Header, searchFrom, StringComparison.Ordinal);
            if (start < 0)
            {
                yield break;
            }

            var bodyStart = start + PemPkcs7Header.Length;
            var end = text.IndexOf(PemPkcs7Footer, bodyStart, StringComparison.Ordinal);
            if (end < 0)
            {
                throw new CryptographicException("PEM PKCS7 block has no END marker.");
            }

            var base64 = string.Concat(text[bodyStart..end].Where(c => !char.IsWhiteSpace(c)));
            yield return Convert.FromBase64String(base64);
            searchFrom = end + PemPkcs7Footer.Length;
        }
    }

    private (List<X509Certificate2> Roots, List<X509Certificate2> Intermediates) Load()
    {
        var roots = new List<X509Certificate2>();
        var intermediates = new List<X509Certificate2>();

        if (!Directory.Exists(SourcePath))
        {
            _logger.LogWarning("{Store} trust directory '{Path}' does not exist. Chain checks against this store will degrade to WARNING.", _storeName, SourcePath);
            return (roots, intermediates);
        }

        var seenThumbprints = new HashSet<string>(StringComparer.Ordinal);
        var files = Directory.EnumerateFiles(SourcePath, "*", SearchOption.AllDirectories)
            .Where(f => SupportedExtensions.Contains(Path.GetExtension(f)))
            .OrderBy(f => f, StringComparer.Ordinal);

        foreach (var file in files)
        {
            var relativePath = Path.GetRelativePath(SourcePath, file);
            X509Certificate2Collection collection;
            try
            {
                collection = ReadCertificates(File.ReadAllBytes(file));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                _logger.LogWarning(ex, "Skipping unreadable CA certificate file '{File}'.", relativePath);
                continue;
            }

            int fileRoots = 0, fileIntermediates = 0, fileDuplicates = 0, fileSkipped = 0;
            foreach (var certificate in collection)
            {
                if (!seenThumbprints.Add(certificate.GetCertHashString(HashAlgorithmName.SHA256)))
                {
                    fileDuplicates++;
                    continue;
                }

                if (!IsCertificateAuthority(certificate))
                {
                    fileSkipped++;
                    _logger.LogInformation(
                        "Ignoring non-CA certificate '{Subject}' in '{File}': BasicConstraints CA is not set.",
                        certificate.Subject, relativePath);
                    continue;
                }

                if (IsSelfSigned(certificate))
                {
                    roots.Add(certificate);
                    fileRoots++;
                }
                else
                {
                    intermediates.Add(certificate);
                    fileIntermediates++;
                }
            }

            _logger.LogInformation(
                "CA file '{File}': {RootCount} root, {IntermediateCount} intermediate, {DuplicateCount} duplicate, {SkippedCount} ignored.",
                relativePath, fileRoots, fileIntermediates, fileDuplicates, fileSkipped);
        }

        _logger.LogInformation(
            "Loaded {RootCount} root and {IntermediateCount} intermediate {Store} certificates from '{Path}'. Intermediates: {Intermediates}.",
            roots.Count, intermediates.Count, _storeName, SourcePath,
            string.Join("; ", intermediates.Select(c => c.GetNameInfo(X509NameType.SimpleName, false))));

        return (roots, intermediates);
    }
}
