using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

internal sealed record OcspSingleResponse(
    RevocationStatus Status,
    DateTimeOffset ThisUpdate,
    DateTimeOffset? NextUpdate,
    DateTimeOffset? RevocationTime,
    X509RevocationReason? RevocationReason,
    DateTimeOffset? ArchiveCutoff);

internal sealed record OcspParseResult(OcspSingleResponse? Response, string? FailureReason)
{
    public static OcspParseResult Failed(string reason) => new(null, reason);
}

internal static class OcspProtocol
{
    private const string BasicResponseOid = "1.3.6.1.5.5.7.48.1.1";
    private const string ArchiveCutoffOid = "1.3.6.1.5.5.7.48.1.6";
    private const string OcspSigningEkuOid = "1.3.6.1.5.5.7.3.9";

    private static readonly string[] ResponseStatusNames =
    {
        "SUCCESSFUL", "MALFORMED_REQUEST", "INTERNAL_ERROR", "TRY_LATER", "STATUS_4", "SIG_REQUIRED", "UNAUTHORIZED"
    };

    public static byte[] BuildRequest(X509Certificate2 certificate, X509Certificate2 issuer)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
        {
            WriteCertId(writer, certificate, issuer, HashAlgorithmName.SHA1, PkixAsn.Sha1Oid);
        }

        return writer.Encode();
    }

    public static OcspParseResult ParseResponse(
        byte[] data,
        X509Certificate2 certificate,
        X509Certificate2 issuer)
    {
        try
        {
            var response = new AsnReader(data, AsnEncodingRules.BER).ReadSequence();
            var status = response.ReadEnumeratedValue<OcspResponseStatus>();
            if (status != OcspResponseStatus.Successful)
            {
                var index = (int)status;
                var name = index >= 0 && index < ResponseStatusNames.Length ? ResponseStatusNames[index] : index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return OcspParseResult.Failed("OCSP_RESPONSE_" + name);
            }

            var responseBytes = response.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)).ReadSequence();
            if (!string.Equals(responseBytes.ReadObjectIdentifier(), BasicResponseOid, StringComparison.Ordinal))
            {
                return OcspParseResult.Failed("OCSP_UNSUPPORTED_RESPONSE_TYPE");
            }

            var basic = new AsnReader(responseBytes.ReadOctetString(), AsnEncodingRules.BER).ReadSequence();
            var tbs = basic.ReadEncodedValue();
            var signatureAlgorithm = PkixAsn.ReadAlgorithmIdentifier(basic);
            var signature = basic.ReadBitString(out _);
            var embedded = new List<X509Certificate2>();
            var certsTag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
            if (basic.HasData && basic.PeekTag().HasSameClassAndValue(certsTag))
            {
                var certs = basic.ReadSequence(certsTag).ReadSequence();
                while (certs.HasData)
                {
                    embedded.Add(new X509Certificate2(certs.ReadEncodedValue().ToArray()));
                }
            }

            try
            {
                return ParseTbs(tbs, signatureAlgorithm, signature, embedded, certificate, issuer);
            }
            finally
            {
                foreach (var cert in embedded)
                {
                    cert.Dispose();
                }
            }
        }
        catch (AsnContentException)
        {
            return OcspParseResult.Failed("OCSP_MALFORMED_RESPONSE");
        }
        catch (CryptographicException)
        {
            return OcspParseResult.Failed("OCSP_MALFORMED_RESPONSE");
        }
    }

    private static OcspParseResult ParseTbs(
        ReadOnlyMemory<byte> tbs,
        PkixAsn.AlgorithmIdentifier signatureAlgorithm,
        byte[] signature,
        IReadOnlyList<X509Certificate2> embedded,
        X509Certificate2 certificate,
        X509Certificate2 issuer)
    {
        var data = new AsnReader(tbs, AsnEncodingRules.BER).ReadSequence();
        var versionTag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
        if (data.PeekTag().HasSameClassAndValue(versionTag))
        {
            data.ReadEncodedValue();
        }

        data.ReadEncodedValue();
        var producedAt = data.ReadGeneralizedTime();

        if (!IsSignedByAuthorizedResponder(tbs.Span, signatureAlgorithm, signature, embedded, issuer, producedAt))
        {
            return OcspParseResult.Failed("OCSP_SIGNATURE_INVALID");
        }

        var responses = data.ReadSequence();
        DateTimeOffset? responseArchiveCutoff = null;
        var extensionsTag = new Asn1Tag(TagClass.ContextSpecific, 1, true);
        if (data.HasData && data.PeekTag().HasSameClassAndValue(extensionsTag))
        {
            responseArchiveCutoff = ReadArchiveCutoff(data.ReadSequence(extensionsTag).ReadSequence());
        }

        while (responses.HasData)
        {
            var single = responses.ReadSequence();
            var certId = single.ReadSequence();
            var hashOid = PkixAsn.ReadAlgorithmIdentifier(certId).Oid;
            var nameHash = certId.ReadOctetString();
            var keyHash = certId.ReadOctetString();
            var serial = certId.ReadIntegerBytes();
            if (!PkixAsn.TryGetDigestAlgorithm(hashOid, out var hashAlgorithm) ||
                !PkixAsn.SerialEquals(serial.Span, certificate.SerialNumberBytes.Span) ||
                !nameHash.AsSpan().SequenceEqual(PkixAsn.Hash(hashAlgorithm, issuer.SubjectName.RawData)) ||
                !keyHash.AsSpan().SequenceEqual(PkixAsn.Hash(hashAlgorithm, issuer.PublicKey.EncodedKeyValue.RawData)))
            {
                continue;
            }

            var statusTag = single.PeekTag();
            RevocationStatus status;
            DateTimeOffset? revocationTime = null;
            X509RevocationReason? reason = null;
            switch (statusTag.TagValue)
            {
                case 0 when statusTag.TagClass == TagClass.ContextSpecific:
                    single.ReadNull(new Asn1Tag(TagClass.ContextSpecific, 0));
                    status = RevocationStatus.Good;
                    break;
                case 1 when statusTag.TagClass == TagClass.ContextSpecific:
                    var revoked = single.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true));
                    revocationTime = revoked.ReadGeneralizedTime();
                    var reasonTag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
                    if (revoked.HasData && revoked.PeekTag().HasSameClassAndValue(reasonTag))
                    {
                        reason = revoked.ReadSequence(reasonTag).ReadEnumeratedValue<X509RevocationReason>();
                    }

                    status = RevocationStatus.Revoked;
                    break;
                default:
                    single.ReadEncodedValue();
                    status = RevocationStatus.Unknown;
                    break;
            }

            var thisUpdate = single.ReadGeneralizedTime();
            DateTimeOffset? nextUpdate = null;
            var nextUpdateTag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
            if (single.HasData && single.PeekTag().HasSameClassAndValue(nextUpdateTag))
            {
                nextUpdate = single.ReadSequence(nextUpdateTag).ReadGeneralizedTime();
            }

            var archiveCutoff = responseArchiveCutoff;
            var singleExtensionsTag = new Asn1Tag(TagClass.ContextSpecific, 1, true);
            if (single.HasData && single.PeekTag().HasSameClassAndValue(singleExtensionsTag))
            {
                archiveCutoff = ReadArchiveCutoff(single.ReadSequence(singleExtensionsTag).ReadSequence()) ?? archiveCutoff;
            }

            return new OcspParseResult(
                new OcspSingleResponse(status, thisUpdate, nextUpdate, revocationTime, reason, archiveCutoff),
                null);
        }

        return OcspParseResult.Failed("OCSP_CERT_ID_NOT_IN_RESPONSE");
    }

    private static bool IsSignedByAuthorizedResponder(
        ReadOnlySpan<byte> tbs,
        PkixAsn.AlgorithmIdentifier signatureAlgorithm,
        byte[] signature,
        IReadOnlyList<X509Certificate2> embedded,
        X509Certificate2 issuer,
        DateTimeOffset producedAt)
    {
        if (PkixAsn.VerifySignature(issuer, signatureAlgorithm, tbs, signature))
        {
            return true;
        }

        foreach (var responder in embedded)
        {
            if (IsDelegatedResponder(responder, issuer, producedAt) &&
                PkixAsn.VerifySignature(responder, signatureAlgorithm, tbs, signature))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDelegatedResponder(X509Certificate2 responder, X509Certificate2 issuer, DateTimeOffset producedAt)
    {
        if (!PkixAsn.NamesEqual(responder.IssuerName.RawData, issuer.SubjectName) ||
            producedAt < responder.NotBefore.ToUniversalTime() ||
            producedAt > responder.NotAfter.ToUniversalTime())
        {
            return false;
        }

        var hasOcspSigning = responder.Extensions
            .OfType<X509EnhancedKeyUsageExtension>()
            .Any(eku => eku.EnhancedKeyUsages.Cast<Oid>().Any(o => string.Equals(o.Value, OcspSigningEkuOid, StringComparison.Ordinal)));
        if (!hasOcspSigning)
        {
            return false;
        }

        try
        {
            var certificate = new AsnReader(responder.RawData, AsnEncodingRules.DER).ReadSequence();
            var tbsCertificate = certificate.ReadEncodedValue();
            var algorithm = PkixAsn.ReadAlgorithmIdentifier(certificate);
            var certificateSignature = certificate.ReadBitString(out _);
            return PkixAsn.VerifySignature(issuer, algorithm, tbsCertificate.Span, certificateSignature);
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    private static DateTimeOffset? ReadArchiveCutoff(AsnReader extensions)
    {
        DateTimeOffset? cutoff = null;
        while (extensions.HasData)
        {
            var (oid, _, value) = CrlDocument.ReadExtension(extensions);
            if (string.Equals(oid, ArchiveCutoffOid, StringComparison.Ordinal))
            {
                cutoff = new AsnReader(value, AsnEncodingRules.BER).ReadGeneralizedTime();
            }
        }

        return cutoff;
    }

    internal static void WriteCertId(
        AsnWriter writer,
        X509Certificate2 certificate,
        X509Certificate2 issuer,
        HashAlgorithmName hashAlgorithm,
        string hashOid)
    {
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(hashOid);
                writer.WriteNull();
            }

            writer.WriteOctetString(PkixAsn.Hash(hashAlgorithm, issuer.SubjectName.RawData));
            writer.WriteOctetString(PkixAsn.Hash(hashAlgorithm, issuer.PublicKey.EncodedKeyValue.RawData));
            writer.WriteInteger(certificate.SerialNumberBytes.Span);
        }
    }

    private enum OcspResponseStatus
    {
        Successful = 0
    }
}
