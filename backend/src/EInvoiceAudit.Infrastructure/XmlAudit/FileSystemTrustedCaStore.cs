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

/// <summary>
/// Loads Vietnamese CA certificates once from <c>VN_CA_CERTS_PATH</c>.
/// Self-signed certificates become trust anchors; others are treated as intermediates.
/// </summary>
public sealed class FileSystemTrustedCaStore : ITrustedCaStore
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cer", ".crt", ".pem", ".der"
    };

    private readonly ILogger<FileSystemTrustedCaStore> _logger;
    private readonly Lazy<(List<X509Certificate2> Roots, List<X509Certificate2> Intermediates)> _certificates;

    public FileSystemTrustedCaStore(IOptions<SignatureVerifierOptions> options, ILogger<FileSystemTrustedCaStore> logger)
    {
        _logger = logger;
        SourcePath = Path.GetFullPath(options.Value.VnCaCertsPath);
        _certificates = new Lazy<(List<X509Certificate2>, List<X509Certificate2>)>(Load, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public string SourcePath { get; }

    public IReadOnlyList<X509Certificate2> GetRoots() => _certificates.Value.Roots;

    public IReadOnlyList<X509Certificate2> GetIntermediates() => _certificates.Value.Intermediates;

    private (List<X509Certificate2> Roots, List<X509Certificate2> Intermediates) Load()
    {
        var roots = new List<X509Certificate2>();
        var intermediates = new List<X509Certificate2>();

        if (!Directory.Exists(SourcePath))
        {
            _logger.LogWarning("VN CA trust directory '{Path}' does not exist. CA_CHAIN checks will degrade to WARNING.", SourcePath);
            return (roots, intermediates);
        }

        foreach (var file in Directory.EnumerateFiles(SourcePath))
        {
            if (!SupportedExtensions.Contains(Path.GetExtension(file)))
            {
                continue;
            }

            try
            {
                var bytes = File.ReadAllBytes(file);
                var collection = new X509Certificate2Collection();
                var text = Encoding.ASCII.GetString(bytes);
                if (text.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
                {
                    collection.ImportFromPem(text);
                }
                else
                {
                    collection.Add(new X509Certificate2(bytes));
                }

                foreach (var certificate in collection)
                {
                    if (IsSelfSigned(certificate))
                    {
                        roots.Add(certificate);
                    }
                    else
                    {
                        intermediates.Add(certificate);
                    }
                }
            }
            catch (CryptographicException ex)
            {
                _logger.LogWarning(ex, "Skipping unreadable CA certificate file '{File}'.", file);
            }
        }

        _logger.LogInformation(
            "Loaded {RootCount} root and {IntermediateCount} intermediate VN CA certificates from '{Path}'.",
            roots.Count, intermediates.Count, SourcePath);

        return (roots, intermediates);
    }

    public static bool IsSelfSigned(X509Certificate2 certificate) =>
        certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData);
}
