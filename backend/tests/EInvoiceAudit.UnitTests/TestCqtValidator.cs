using System.Security.Cryptography.X509Certificates;
using EInvoiceAudit.Infrastructure.XmlAudit;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.UnitTests;

internal static class TestCqtValidator
{
    public const string InMemoryCqtStorePath = "in-memory-cqt-ca";

    public static CqtCertificateValidator Create(
        IOptions<SignatureVerifierOptions> options,
        IReadOnlyList<X509Certificate2>? cqtRoots = null,
        IReadOnlyList<X509Certificate2>? cqtIntermediates = null) =>
        new(
            new StaticTrustedCaStore(InMemoryCqtStorePath, cqtRoots, cqtIntermediates),
            options,
            NullLogger<CqtCertificateValidator>.Instance);

    private sealed class StaticTrustedCaStore : ITrustedCaStore
    {
        private readonly IReadOnlyList<X509Certificate2> _roots;
        private readonly IReadOnlyList<X509Certificate2> _intermediates;

        public StaticTrustedCaStore(
            string sourcePath,
            IReadOnlyList<X509Certificate2>? roots,
            IReadOnlyList<X509Certificate2>? intermediates)
        {
            SourcePath = sourcePath;
            _roots = roots ?? Array.Empty<X509Certificate2>();
            _intermediates = intermediates ?? Array.Empty<X509Certificate2>();
        }

        public string SourcePath { get; }
        public IReadOnlyList<X509Certificate2> GetRoots() => _roots;
        public IReadOnlyList<X509Certificate2> GetIntermediates() => _intermediates;
    }
}
