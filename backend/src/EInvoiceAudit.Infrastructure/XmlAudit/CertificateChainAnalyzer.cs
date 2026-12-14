using System.Globalization;
using System.Security.Cryptography.X509Certificates;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public sealed class CertificateChainAnalysis : IDisposable
{
    private readonly X509Chain _chain;

    internal CertificateChainAnalysis(
        X509Chain chain,
        bool built,
        X509ChainStatusFlags flags,
        bool endsAtTrustedRoot,
        (X509Certificate2 Child, X509Certificate2 TrustedParent)? forgedLink,
        X509Certificate2? impersonatedCa,
        X500DistinguishedName? claimedCaName,
        string verificationTimeUtc)
    {
        _chain = chain;
        Built = built;
        Flags = flags;
        EndsAtTrustedRoot = endsAtTrustedRoot;
        ForgedLink = forgedLink;
        ImpersonatedCa = impersonatedCa;
        ClaimedCaName = claimedCaName;
        VerificationTimeUtc = verificationTimeUtc;
    }

    public bool Built { get; }
    public X509ChainStatusFlags Flags { get; }
    public bool EndsAtTrustedRoot { get; }
    public (X509Certificate2 Child, X509Certificate2 TrustedParent)? ForgedLink { get; }
    public X509Certificate2? ImpersonatedCa { get; }
    public X500DistinguishedName? ClaimedCaName { get; }
    public string VerificationTimeUtc { get; }

    public X509Certificate2? Top => _chain.ChainElements.Count == 0 ? null : _chain.ChainElements[^1].Certificate;

    public bool TopIsSelfSigned => Top is { } top && FileSystemTrustedCaStore.IsSelfSigned(top);

    public IReadOnlyList<(X509Certificate2 Certificate, X509ChainStatusFlags Flags)> Elements =>
        _chain.ChainElements
            .Select(e => (e.Certificate, e.ChainElementStatus.Aggregate(X509ChainStatusFlags.NoError, (acc, s) => acc | s.Status)))
            .ToList();

    public string ChainPath => string.Join(
        " -> ",
        _chain.ChainElements.Select(e => e.Certificate.GetNameInfo(X509NameType.SimpleName, false)));

    public void Dispose() => _chain.Dispose();
}

public static class CertificateChainAnalyzer
{
    public static CertificateChainAnalysis Analyze(
        X509Certificate2 signerCertificate,
        IEnumerable<X509Certificate2> embeddedCertificates,
        ITrustedCaStore trustStore,
        SignatureVerifierOptions options,
        DateTimeOffset? signingTimeUtc)
    {
        var roots = trustStore.GetRoots();
        var intermediates = trustStore.GetIntermediates();

        var chain = new X509Chain();
        try
        {
            var policy = chain.ChainPolicy;
            policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            policy.CustomTrustStore.AddRange(roots.ToArray());
            policy.ExtraStore.AddRange(intermediates.ToArray());
            foreach (var embedded in embeddedCertificates)
            {
                if (!string.Equals(embedded.Thumbprint, signerCertificate.Thumbprint, StringComparison.OrdinalIgnoreCase))
                {
                    policy.ExtraStore.Add(embedded);
                }
            }

            policy.RevocationMode = options.RevocationMode;
            policy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
            policy.UrlRetrievalTimeout = TimeSpan.FromSeconds(Math.Max(1, options.RevocationTimeoutSeconds));
            policy.DisableCertificateDownloads = options.DisableCertificateDownloads;
            if (signingTimeUtc is { } signingTime)
            {
                policy.VerificationTime = signingTime.UtcDateTime;
                policy.VerificationTimeIgnored = false;
            }

            var built = chain.Build(signerCertificate);

            var flags = X509ChainStatusFlags.NoError;
            foreach (var status in chain.ChainStatus)
            {
                flags |= status.Status;
            }

            foreach (var element in chain.ChainElements)
            {
                foreach (var status in element.ChainElementStatus)
                {
                    flags |= status.Status;
                }
            }

            var trustedCas = roots.Concat(intermediates).ToList();
            var endsAtTrustedRoot = EndsAtTrustedRoot(chain, roots);
            X509Certificate2? impersonatedCa = null;
            X500DistinguishedName? claimedCaName = null;
            if (chain.ChainElements.Count > 0 && !endsAtTrustedRoot)
            {
                var top = chain.ChainElements[^1].Certificate;
                claimedCaName = FileSystemTrustedCaStore.IsSelfSigned(top) ? top.SubjectName : top.IssuerName;
                impersonatedCa = FindTrustedCaByName(trustedCas, claimedCaName);
            }

            return new CertificateChainAnalysis(
                chain,
                built,
                flags,
                endsAtTrustedRoot,
                FindCertificateNotSignedByTrustedParent(chain, trustedCas),
                impersonatedCa,
                claimedCaName,
                (signingTimeUtc ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture));
        }
        catch
        {
            chain.Dispose();
            throw;
        }
    }

    public static string NormalizeDistinguishedName(X500DistinguishedName name)
    {
        var decoded = name.Decode(X500DistinguishedNameFlags.UseNewLines | X500DistinguishedNameFlags.DoNotUseQuotes);
        var components = decoded
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => string.Join(' ', c.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant())
            .Order(StringComparer.Ordinal);
        return string.Join('\n', components);
    }

    private static (X509Certificate2 Child, X509Certificate2 TrustedParent)? FindCertificateNotSignedByTrustedParent(
        X509Chain chain,
        IReadOnlyCollection<X509Certificate2> trustedCas)
    {
        var trustedThumbprints = trustedCas
            .Select(c => c.Thumbprint)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < chain.ChainElements.Count - 1; i++)
        {
            var element = chain.ChainElements[i];
            var parent = chain.ChainElements[i + 1].Certificate;
            var signatureInvalid = element.ChainElementStatus.Any(s => (s.Status & X509ChainStatusFlags.NotSignatureValid) != 0);
            if (signatureInvalid && trustedThumbprints.Contains(parent.Thumbprint))
            {
                return (element.Certificate, parent);
            }
        }

        return null;
    }

    private static X509Certificate2? FindTrustedCaByName(IEnumerable<X509Certificate2> trustedCas, X500DistinguishedName name)
    {
        var normalized = NormalizeDistinguishedName(name);
        return trustedCas.FirstOrDefault(ca =>
            string.Equals(NormalizeDistinguishedName(ca.SubjectName), normalized, StringComparison.Ordinal));
    }

    private static bool EndsAtTrustedRoot(X509Chain chain, IReadOnlyList<X509Certificate2> trustedRoots)
    {
        if (chain.ChainElements.Count == 0 || trustedRoots.Count == 0)
        {
            return false;
        }

        var topThumbprint = chain.ChainElements[^1].Certificate.Thumbprint;
        return trustedRoots.Any(r => string.Equals(r.Thumbprint, topThumbprint, StringComparison.OrdinalIgnoreCase));
    }
}
