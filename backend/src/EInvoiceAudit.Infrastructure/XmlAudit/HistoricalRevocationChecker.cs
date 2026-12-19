using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public interface IHistoricalRevocationChecker
{
    RevocationEvidence Check(X509Certificate2 certificate, X509Certificate2 issuer, DateTimeOffset signingTimeUtc);
}

public sealed class HistoricalRevocationChecker : IHistoricalRevocationChecker
{
    public const string NoRevocationEndpointsReason = "NO_REVOCATION_ENDPOINTS";
    public const string CrlUnavailableReason = "CRL_UNAVAILABLE";
    public const string CrlMalformedReason = "CRL_MALFORMED";
    public const string CrlIssuerMismatchReason = "CRL_ISSUER_MISMATCH";
    public const string CrlSignatureInvalidReason = "CRL_SIGNATURE_INVALID";
    public const string CrlUnsupportedReason = "CRL_UNSUPPORTED";
    public const string CrlFromFutureReason = "CRL_FROM_FUTURE";
    public const string CrlNotAuthoritativeReason = "CRL_NOT_AUTHORITATIVE_FOR_SIGNING_TIME";
    public const string CrlExpiredCertificateRemovedReason = "CRL_AFTER_CERT_EXPIRY_WITHOUT_EXPIRED_CERTS_ON_CRL";
    public const string OcspUnavailableReason = "OCSP_UNAVAILABLE";
    public const string OcspUnknownReason = "OCSP_CERT_STATUS_UNKNOWN";
    public const string OcspFromFutureReason = "OCSP_FROM_FUTURE";
    public const string OcspNotAuthoritativeReason = "OCSP_NOT_AUTHORITATIVE_FOR_SIGNING_TIME";
    public const string OcspExpiredCertificateReason = "OCSP_AFTER_CERT_EXPIRY_WITHOUT_ARCHIVE_CUTOFF";

    private const string CrlDistributionPointsOid = "2.5.29.31";
    private const string AuthorityInfoAccessOid = "1.3.6.1.5.5.7.1.1";
    private const string OcspAccessMethodOid = "1.3.6.1.5.5.7.48.1";
    private const int MaxEndpointsPerKind = 4;

    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);

    private readonly IRevocationDataSource _source;
    private readonly ICrlArchive _archive;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _timeout;
    private readonly ILogger<HistoricalRevocationChecker> _logger;

    public HistoricalRevocationChecker(
        IRevocationDataSource source,
        ICrlArchive archive,
        IOptions<SignatureVerifierOptions> options,
        TimeProvider timeProvider,
        ILogger<HistoricalRevocationChecker> logger)
    {
        _source = source;
        _archive = archive;
        _timeProvider = timeProvider;
        _timeout = TimeSpan.FromSeconds(Math.Max(1, options.Value.RevocationTimeoutSeconds));
        _logger = logger;
    }

    public RevocationEvidence Check(X509Certificate2 certificate, X509Certificate2 issuer, DateTimeOffset signingTimeUtc)
    {
        var now = _timeProvider.GetUtcNow();
        var crlUris = ReadCrlDistributionPoints(certificate);
        var ocspUris = ReadOcspEndpoints(certificate);
        if (crlUris.Count == 0 && ocspUris.Count == 0)
        {
            return RevocationEvidence.Unknown(NoRevocationEndpointsReason);
        }

        RevocationEvidence? good = null;
        var failures = new List<string>();
        var inconclusiveCrls = new List<string>();
        foreach (var uri in crlUris)
        {
            var evidence = CheckCrl(uri, certificate, issuer, signingTimeUtc, now);
            if (evidence.Status == RevocationStatus.Revoked)
            {
                return evidence;
            }

            if (evidence.Status == RevocationStatus.Good)
            {
                good ??= evidence;
            }
            else
            {
                failures.Add(evidence.Reason);
                inconclusiveCrls.AddRange(evidence.CrlSha256);
            }
        }

        if (good is not null)
        {
            return good;
        }

        foreach (var uri in ocspUris)
        {
            var evidence = CheckOcsp(uri, certificate, issuer, signingTimeUtc, now);
            if (evidence.Status != RevocationStatus.Unknown)
            {
                return evidence;
            }

            failures.Add(evidence.Reason);
        }

        return RevocationEvidence.Unknown(string.Join(';', failures.Distinct(StringComparer.Ordinal))).WithCrls(inconclusiveCrls);
    }

    private RevocationEvidence CheckCrl(
        Uri uri,
        X509Certificate2 certificate,
        X509Certificate2 issuer,
        DateTimeOffset signingTime,
        DateTimeOffset now)
    {
        var data = _source.GetCrl(uri, _timeout);
        if (data is null)
        {
            return RevocationEvidence.Unknown(CrlUnavailableReason, RevocationSources.Crl);
        }

        try
        {
            if (!CrlDocument.TryParse(data, out var crl) || crl is null)
            {
                return RevocationEvidence.Unknown(CrlMalformedReason, RevocationSources.Crl);
            }

            if (!PkixAsn.NamesEqual(crl.Issuer.Span, issuer.SubjectName))
            {
                return RevocationEvidence.Unknown(CrlIssuerMismatchReason, RevocationSources.Crl);
            }

            if (!crl.IsSignedBy(issuer))
            {
                _logger.LogWarning(
                    "SECURITY: CRL from {Uri} is not signed by the key of issuer {Issuer}.", uri, issuer.Subject);
                return RevocationEvidence.Unknown(CrlSignatureInvalidReason, RevocationSources.Crl);
            }

            var evidence = EvaluateCrl(crl, data, certificate, issuer, signingTime, now);
            return evidence.Reason is CrlUnsupportedReason or CrlFromFutureReason
                ? evidence
                : evidence.WithCrls(new[] { Hash(data) });
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException or ArgumentException)
        {
            return RevocationEvidence.Unknown(CrlMalformedReason, RevocationSources.Crl);
        }
    }

    private RevocationEvidence EvaluateCrl(
        CrlDocument crl,
        byte[] data,
        X509Certificate2 certificate,
        X509Certificate2 issuer,
        DateTimeOffset signingTime,
        DateTimeOffset now)
    {
        var isCa = IsCertificateAuthority(certificate);
        if (!CoversScope(crl, isCa))
        {
            return RevocationEvidence.Unknown(CrlUnsupportedReason, RevocationSources.Crl);
        }

        if (crl.ThisUpdate > now + ClockSkew)
        {
            return RevocationEvidence.Unknown(CrlFromFutureReason, RevocationSources.Crl);
        }

        if (isCa && crl.CrlNumber is { } crlNumber)
        {
            _archive.Store(issuer.SubjectName, crlNumber, data);
        }

        var entry = crl.FindEntry(certificate.SerialNumberBytes.Span);
        if (entry is not null && entry.Reason != X509RevocationReason.RemoveFromCrl)
        {
            if (entry.HasCriticalUnsupportedExtension || entry.NamesOtherIssuer)
            {
                return RevocationEvidence.Unknown(CrlUnsupportedReason, RevocationSources.Crl);
            }

            return RevocationEvidence.Revoked(RevocationSources.Crl, entry.RevocationTimeUtc, entry.Reason, crl.ThisUpdate);
        }

        if (!CoversSigningTime(crl.ThisUpdate, crl.NextUpdate, signingTime, now))
        {
            return RevocationEvidence.Unknown(CrlNotAuthoritativeReason, RevocationSources.Crl);
        }

        var notAfter = certificate.NotAfter.ToUniversalTime();
        if (crl.ThisUpdate > notAfter && !(crl.ExpiredCertsOnCrl is { } expiredCutoff && expiredCutoff <= notAfter))
        {
            return CheckArchivedCrls(crl, data, certificate, issuer, signingTime, notAfter, isCa);
        }

        return RevocationEvidence.Good(RevocationSources.Crl, crl.ThisUpdate);
    }

    private RevocationEvidence CheckArchivedCrls(
        CrlDocument current,
        byte[] currentData,
        X509Certificate2 certificate,
        X509Certificate2 issuer,
        DateTimeOffset signingTime,
        DateTimeOffset notAfter,
        bool isCa)
    {
        var crls = _archive.Find(issuer.SubjectName)
            .Select(data => (Data: data, Crl: CrlDocument.TryParse(data, out var crl) ? crl : null))
            .Where(item => item.Crl is { } crl && crl.ThisUpdate <= current.ThisUpdate && CoversScope(crl, isCa) && crl.IsSignedBy(issuer))
            .Select(item => (item.Data, Crl: item.Crl!))
            .Append((Data: currentData, Crl: current))
            .OrderBy(item => item.Crl.ThisUpdate)
            .ToList();

        foreach (var (data, crl) in crls)
        {
            var entry = crl.FindEntry(certificate.SerialNumberBytes.Span);
            if (entry is null)
            {
                continue;
            }

            return entry.HasCriticalUnsupportedExtension || entry.NamesOtherIssuer
                ? RevocationEvidence.Unknown(CrlUnsupportedReason, RevocationSources.Crl)
                : RevocationEvidence.Revoked(RevocationSources.Crl, entry.RevocationTimeUtc, entry.Reason, crl.ThisUpdate)
                    .WithCrls(new[] { Hash(data) });
        }

        foreach (var (data, crl) in crls)
        {
            if (crl.ThisUpdate <= notAfter)
            {
                if (crl.ThisUpdate >= signingTime)
                {
                    return RevocationEvidence.Good(RevocationSources.Crl, crl.ThisUpdate).WithCrls(new[] { Hash(data) });
                }

                continue;
            }

            var previous = crls.FirstOrDefault(p => p.Crl.ThisUpdate <= notAfter && p.Crl.CrlNumber + 1 == crl.CrlNumber);
            if (previous.Crl is not null)
            {
                return RevocationEvidence.Good(RevocationSources.Crl, crl.ThisUpdate).WithCrls(new[] { Hash(previous.Data), Hash(data) });
            }
        }

        return RevocationEvidence.Unknown(CrlExpiredCertificateRemovedReason, RevocationSources.Crl);
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static bool CoversScope(CrlDocument crl, bool isCa) =>
        !crl.IsDelta &&
        !crl.HasUnsupportedCriticalExtension &&
        !crl.PartialScope &&
        !(crl.OnlyUserCertificates && isCa) &&
        !(crl.OnlyCaCertificates && !isCa);

    private RevocationEvidence CheckOcsp(
        Uri uri,
        X509Certificate2 certificate,
        X509Certificate2 issuer,
        DateTimeOffset signingTime,
        DateTimeOffset now)
    {
        byte[] request;
        try
        {
            request = OcspProtocol.BuildRequest(certificate, issuer);
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            return RevocationEvidence.Unknown(OcspUnavailableReason, RevocationSources.Ocsp);
        }

        var data = _source.PostOcsp(uri, request, _timeout);
        if (data is null)
        {
            return RevocationEvidence.Unknown(OcspUnavailableReason, RevocationSources.Ocsp);
        }

        var parsed = OcspProtocol.ParseResponse(data, certificate, issuer);
        if (parsed.Response is not { } response)
        {
            if (string.Equals(parsed.FailureReason, "OCSP_SIGNATURE_INVALID", StringComparison.Ordinal))
            {
                _logger.LogWarning(
                    "SECURITY: OCSP response from {Uri} is not signed by issuer {Issuer} or its authorized responder.", uri, issuer.Subject);
            }

            return RevocationEvidence.Unknown(parsed.FailureReason ?? OcspUnavailableReason, RevocationSources.Ocsp);
        }

        if (response.ThisUpdate > now + ClockSkew)
        {
            return RevocationEvidence.Unknown(OcspFromFutureReason, RevocationSources.Ocsp);
        }

        switch (response.Status)
        {
            case RevocationStatus.Revoked when response.RevocationTime is { } revokedAt:
                return RevocationEvidence.Revoked(RevocationSources.Ocsp, revokedAt, response.RevocationReason, response.ThisUpdate);
            case RevocationStatus.Good:
                if (!CoversSigningTime(response.ThisUpdate, response.NextUpdate, signingTime, now))
                {
                    return RevocationEvidence.Unknown(OcspNotAuthoritativeReason, RevocationSources.Ocsp);
                }

                var notAfter = certificate.NotAfter.ToUniversalTime();
                if (response.ThisUpdate > notAfter && !(response.ArchiveCutoff is { } cutoff && cutoff <= notAfter))
                {
                    return RevocationEvidence.Unknown(OcspExpiredCertificateReason, RevocationSources.Ocsp);
                }

                return RevocationEvidence.Good(RevocationSources.Ocsp, response.ThisUpdate);
            default:
                return RevocationEvidence.Unknown(OcspUnknownReason, RevocationSources.Ocsp);
        }
    }

    private static bool CoversSigningTime(
        DateTimeOffset thisUpdate,
        DateTimeOffset? nextUpdate,
        DateTimeOffset signingTime,
        DateTimeOffset now) =>
        thisUpdate >= signingTime || (nextUpdate is { } next && next > now);

    private static bool IsCertificateAuthority(X509Certificate2 certificate) =>
        certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(bc => bc.CertificateAuthority);

    private static List<Uri> ReadCrlDistributionPoints(X509Certificate2 certificate)
    {
        var uris = new List<Uri>();
        var extension = certificate.Extensions[CrlDistributionPointsOid];
        if (extension is null)
        {
            return uris;
        }

        try
        {
            var points = new AsnReader(extension.RawData, AsnEncodingRules.BER).ReadSequence();
            while (points.HasData)
            {
                var point = points.ReadSequence();
                var nameTag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
                if (!point.HasData || !point.PeekTag().HasSameClassAndValue(nameTag))
                {
                    continue;
                }

                var name = point.ReadSequence(nameTag);
                var fullNameTag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
                if (!name.HasData || !name.PeekTag().HasSameClassAndValue(fullNameTag))
                {
                    continue;
                }

                var reasonsTag = new Asn1Tag(TagClass.ContextSpecific, 1);
                if (point.HasData && point.PeekTag().HasSameClassAndValue(reasonsTag))
                {
                    continue;
                }

                AddUris(name.ReadSequence(fullNameTag), uris);
            }
        }
        catch (AsnContentException)
        {
            return uris;
        }

        return uris.Take(MaxEndpointsPerKind).ToList();
    }

    private static List<Uri> ReadOcspEndpoints(X509Certificate2 certificate)
    {
        var uris = new List<Uri>();
        var extension = certificate.Extensions[AuthorityInfoAccessOid];
        if (extension is null)
        {
            return uris;
        }

        try
        {
            var descriptions = new AsnReader(extension.RawData, AsnEncodingRules.BER).ReadSequence();
            while (descriptions.HasData)
            {
                var description = descriptions.ReadSequence();
                var method = description.ReadObjectIdentifier();
                var location = description.ReadEncodedValue();
                if (!string.Equals(method, OcspAccessMethodOid, StringComparison.Ordinal))
                {
                    continue;
                }

                var reader = new AsnReader(location, AsnEncodingRules.BER);
                AddUri(reader, uris);
            }
        }
        catch (AsnContentException)
        {
            return uris;
        }

        return uris.Take(MaxEndpointsPerKind).ToList();
    }

    private static void AddUris(AsnReader generalNames, List<Uri> uris)
    {
        while (generalNames.HasData)
        {
            AddUri(generalNames, uris);
        }
    }

    private static void AddUri(AsnReader reader, List<Uri> uris)
    {
        var uriTag = new Asn1Tag(TagClass.ContextSpecific, 6);
        if (!reader.PeekTag().HasSameClassAndValue(uriTag))
        {
            reader.ReadEncodedValue();
            return;
        }

        var value = reader.ReadCharacterString(UniversalTagNumber.IA5String, uriTag);
        if (Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
            (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) &&
            !uris.Contains(uri))
        {
            uris.Add(uri);
        }
    }
}
