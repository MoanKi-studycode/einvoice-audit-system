using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

internal sealed record CrlEntry(DateTimeOffset RevocationTimeUtc, X509RevocationReason? Reason, bool HasCriticalUnsupportedExtension, bool NamesOtherIssuer);

internal sealed class CrlDocument
{
    private const string CrlNumberOid = "2.5.29.20";
    private const string AuthorityKeyIdentifierOid = "2.5.29.35";
    private const string DeltaCrlIndicatorOid = "2.5.29.27";
    private const string IssuingDistributionPointOid = "2.5.29.28";
    private const string ExpiredCertsOnCrlOid = "2.5.29.60";
    private const string ReasonCodeOid = "2.5.29.21";
    private const string InvalidityDateOid = "2.5.29.24";
    private const string CertificateIssuerOid = "2.5.29.29";

    private readonly ReadOnlyMemory<byte> _revokedCertificates;

    private CrlDocument(
        ReadOnlyMemory<byte> tbs,
        PkixAsn.AlgorithmIdentifier signatureAlgorithm,
        byte[] signature,
        ReadOnlyMemory<byte> issuer,
        DateTimeOffset thisUpdate,
        DateTimeOffset? nextUpdate,
        ReadOnlyMemory<byte> revokedCertificates)
    {
        Tbs = tbs;
        SignatureAlgorithm = signatureAlgorithm;
        Signature = signature;
        Issuer = issuer;
        ThisUpdate = thisUpdate;
        NextUpdate = nextUpdate;
        _revokedCertificates = revokedCertificates;
    }

    public ReadOnlyMemory<byte> Tbs { get; }
    public PkixAsn.AlgorithmIdentifier SignatureAlgorithm { get; }
    public byte[] Signature { get; }
    public ReadOnlyMemory<byte> Issuer { get; }
    public DateTimeOffset ThisUpdate { get; }
    public DateTimeOffset? NextUpdate { get; }
    public BigInteger? CrlNumber { get; private set; }
    public bool IsDelta { get; private set; }
    public bool HasUnsupportedCriticalExtension { get; private set; }
    public bool OnlyUserCertificates { get; private set; }
    public bool OnlyCaCertificates { get; private set; }
    public bool PartialScope { get; private set; }
    public DateTimeOffset? ExpiredCertsOnCrl { get; private set; }

    public static bool TryParse(byte[] data, out CrlDocument? document)
    {
        document = null;
        var der = DecodePem(data) ?? data;
        try
        {
            var outer = new AsnReader(der, AsnEncodingRules.BER);
            var certificateList = outer.ReadSequence();
            var tbs = certificateList.ReadEncodedValue();
            var signatureAlgorithm = PkixAsn.ReadAlgorithmIdentifier(certificateList);
            var signature = certificateList.ReadBitString(out _);

            var tbsReader = new AsnReader(tbs, AsnEncodingRules.BER).ReadSequence();
            if (tbsReader.PeekTag().HasSameClassAndValue(Asn1Tag.Integer))
            {
                tbsReader.ReadInteger();
            }

            var innerAlgorithm = PkixAsn.ReadAlgorithmIdentifier(tbsReader);
            if (!string.Equals(innerAlgorithm.Oid, signatureAlgorithm.Oid, StringComparison.Ordinal))
            {
                return false;
            }

            var issuer = tbsReader.ReadEncodedValue();
            var thisUpdate = PkixAsn.ReadTime(tbsReader);
            DateTimeOffset? nextUpdate = null;
            if (tbsReader.HasData &&
                (tbsReader.PeekTag().HasSameClassAndValue(Asn1Tag.UtcTime) ||
                 tbsReader.PeekTag().HasSameClassAndValue(Asn1Tag.GeneralizedTime)))
            {
                nextUpdate = PkixAsn.ReadTime(tbsReader);
            }

            ReadOnlyMemory<byte> revoked = ReadOnlyMemory<byte>.Empty;
            if (tbsReader.HasData && tbsReader.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
            {
                revoked = tbsReader.ReadEncodedValue();
            }

            var parsed = new CrlDocument(tbs, signatureAlgorithm, signature, issuer, thisUpdate, nextUpdate, revoked);

            var extensionsTag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
            if (tbsReader.HasData && tbsReader.PeekTag().HasSameClassAndValue(extensionsTag))
            {
                parsed.ReadCrlExtensions(tbsReader.ReadSequence(extensionsTag).ReadSequence());
            }

            tbsReader.ThrowIfNotEmpty();
            document = parsed;
            return true;
        }
        catch (AsnContentException)
        {
            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public bool IsSignedBy(X509Certificate2 issuer) =>
        PkixAsn.VerifySignature(issuer, SignatureAlgorithm, Tbs.Span, Signature);

    public CrlEntry? FindEntry(ReadOnlySpan<byte> serial)
    {
        if (_revokedCertificates.IsEmpty)
        {
            return null;
        }

        var list = new AsnReader(_revokedCertificates, AsnEncodingRules.BER).ReadSequence();
        while (list.HasData)
        {
            var entry = list.ReadSequence();
            var entrySerial = entry.ReadIntegerBytes();
            if (!PkixAsn.SerialEquals(entrySerial.Span, serial))
            {
                continue;
            }

            var revocationTime = PkixAsn.ReadTime(entry);
            X509RevocationReason? reason = null;
            DateTimeOffset? invalidityDate = null;
            var unsupportedCritical = false;
            var namesOtherIssuer = false;
            if (entry.HasData)
            {
                var extensions = entry.ReadSequence();
                while (extensions.HasData)
                {
                    var (oid, critical, value) = ReadExtension(extensions);
                    switch (oid)
                    {
                        case ReasonCodeOid:
                            reason = new AsnReader(value, AsnEncodingRules.BER).ReadEnumeratedValue<X509RevocationReason>();
                            break;
                        case InvalidityDateOid:
                            invalidityDate = new AsnReader(value, AsnEncodingRules.BER).ReadGeneralizedTime();
                            break;
                        case CertificateIssuerOid:
                            namesOtherIssuer = true;
                            break;
                        default:
                            unsupportedCritical |= critical;
                            break;
                    }
                }
            }

            if (invalidityDate is { } invalid && invalid < revocationTime)
            {
                revocationTime = invalid;
            }

            return new CrlEntry(revocationTime, reason, unsupportedCritical, namesOtherIssuer);
        }

        return null;
    }

    private void ReadCrlExtensions(AsnReader extensions)
    {
        while (extensions.HasData)
        {
            var (oid, critical, value) = ReadExtension(extensions);
            switch (oid)
            {
                case CrlNumberOid:
                    CrlNumber = new AsnReader(value, AsnEncodingRules.BER).ReadInteger();
                    break;
                case AuthorityKeyIdentifierOid:
                    break;
                case DeltaCrlIndicatorOid:
                    IsDelta = true;
                    break;
                case ExpiredCertsOnCrlOid:
                    ExpiredCertsOnCrl = new AsnReader(value, AsnEncodingRules.BER).ReadGeneralizedTime();
                    break;
                case IssuingDistributionPointOid:
                    ReadIssuingDistributionPoint(value);
                    break;
                default:
                    HasUnsupportedCriticalExtension |= critical;
                    break;
            }
        }
    }

    private void ReadIssuingDistributionPoint(ReadOnlyMemory<byte> value)
    {
        var idp = new AsnReader(value, AsnEncodingRules.BER).ReadSequence();
        while (idp.HasData)
        {
            var tag = idp.PeekTag();
            if (tag.TagClass != TagClass.ContextSpecific)
            {
                idp.ReadEncodedValue();
                continue;
            }

            switch (tag.TagValue)
            {
                case 1:
                    OnlyUserCertificates = idp.ReadBoolean(new Asn1Tag(TagClass.ContextSpecific, 1));
                    break;
                case 2:
                    OnlyCaCertificates = idp.ReadBoolean(new Asn1Tag(TagClass.ContextSpecific, 2));
                    break;
                case 3:
                    idp.ReadEncodedValue();
                    PartialScope = true;
                    break;
                case 4:
                    PartialScope |= idp.ReadBoolean(new Asn1Tag(TagClass.ContextSpecific, 4));
                    break;
                case 5:
                    PartialScope |= idp.ReadBoolean(new Asn1Tag(TagClass.ContextSpecific, 5));
                    break;
                default:
                    idp.ReadEncodedValue();
                    break;
            }
        }
    }

    internal static (string Oid, bool Critical, ReadOnlyMemory<byte> Value) ReadExtension(AsnReader extensions)
    {
        var extension = extensions.ReadSequence();
        var oid = extension.ReadObjectIdentifier();
        var critical = false;
        if (extension.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean))
        {
            critical = extension.ReadBoolean();
        }

        var value = extension.ReadOctetString();
        extension.ThrowIfNotEmpty();
        return (oid, critical, value);
    }

    private static byte[]? DecodePem(byte[] data)
    {
        if (data.Length == 0 || data[0] == 0x30)
        {
            return null;
        }

        var text = Encoding.ASCII.GetString(data);
        if (!PemEncoding.TryFind(text, out var fields))
        {
            return null;
        }

        var label = text[fields.Label];
        if (!string.Equals(label, "X509 CRL", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(text[fields.Base64Data]);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
