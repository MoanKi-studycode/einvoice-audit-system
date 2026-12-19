using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml;
using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public sealed class CrlSnapshotProvider : ICrlSnapshotProvider
{
    private const int MaxChainLength = 8;

    private readonly ICrlArchive _archive;
    private readonly ITrustedCaStore _trustStore;

    public CrlSnapshotProvider(ICrlArchive archive, ITrustedCaStore trustStore)
    {
        _archive = archive;
        _trustStore = trustStore;
    }

    public IReadOnlyList<CrlSnapshot> FindForSellerSignature(byte[] xmlContent)
    {
        var embedded = ReadSellerCertificates(xmlContent);
        var signer = embedded.Find(c => !IsCertificateAuthority(c));
        try
        {
            return FindIssuers(embedded)
                .SelectMany(_archive.Find)
                .Select(content => ToSnapshot(content, signer))
                .OfType<CrlSnapshot>()
                .ToList();
        }
        finally
        {
            embedded.ForEach(certificate => certificate.Dispose());
        }
    }

    private List<X500DistinguishedName> FindIssuers(IReadOnlyList<X509Certificate2> embedded)
    {
        var candidates = embedded.Concat(_trustStore.GetIntermediates()).Concat(_trustStore.GetRoots()).ToList();
        var issuers = new Dictionary<string, X500DistinguishedName>(StringComparer.Ordinal);
        foreach (var certificate in embedded)
        {
            var current = certificate;
            for (var depth = 0; depth < MaxChainLength; depth++)
            {
                var issuerName = CertificateChainAnalyzer.NormalizeDistinguishedName(current.IssuerName);
                if (!issuers.TryAdd(issuerName, current.IssuerName))
                {
                    break;
                }

                var parent = candidates.FirstOrDefault(c =>
                    string.Equals(CertificateChainAnalyzer.NormalizeDistinguishedName(c.SubjectName), issuerName, StringComparison.Ordinal));
                if (parent is null)
                {
                    break;
                }

                current = parent;
            }
        }

        return issuers.Values.ToList();
    }

    private static List<X509Certificate2> ReadSellerCertificates(byte[] xmlContent)
    {
        var root = XmlNodeHelpers.FindInvoiceRoot(SecureXmlLoader.Load(xmlContent));
        var signature = XmlNodeHelpers.FindSignature(XmlNodeHelpers.Child(XmlNodeHelpers.Child(root, "DSCKS"), "NBan"));
        var certificates = new List<X509Certificate2>();
        foreach (var element in signature?.GetElementsByTagName("*").OfType<XmlElement>().Where(e => e.LocalName == "X509Certificate") ?? Enumerable.Empty<XmlElement>())
        {
            try
            {
                certificates.Add(new X509Certificate2(Convert.FromBase64String(element.InnerText)));
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException)
            {
                continue;
            }
        }

        return certificates;
    }

    private static bool IsCertificateAuthority(X509Certificate2 certificate) =>
        certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(e => e.CertificateAuthority);

    private static CrlSnapshot? ToSnapshot(byte[] content, X509Certificate2? signer) =>
        CrlDocument.TryParse(content, out var crl) && crl is not null
            ? new CrlSnapshot(
                content,
                new X500DistinguishedName(crl.Issuer.ToArray()).Name,
                crl.CrlNumber?.ToString(),
                crl.ThisUpdate,
                crl.NextUpdate,
                signer is not null && PkixAsn.NamesEqual(crl.Issuer.Span, signer.IssuerName))
            : null;
}
