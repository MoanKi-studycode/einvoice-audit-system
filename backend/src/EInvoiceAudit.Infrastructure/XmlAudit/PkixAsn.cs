using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

internal static class PkixAsn
{
    internal const string Sha1Oid = "1.3.14.3.2.26";
    internal const string Sha256Oid = "2.16.840.1.101.3.4.2.1";
    internal const string Sha384Oid = "2.16.840.1.101.3.4.2.2";
    internal const string Sha512Oid = "2.16.840.1.101.3.4.2.3";

    private const string RsaPssOid = "1.2.840.113549.1.1.10";
    private const string Mgf1Oid = "1.2.840.113549.1.1.8";

    private static readonly Dictionary<string, HashAlgorithmName> RsaPkcs1Algorithms = new(StringComparer.Ordinal)
    {
        ["1.2.840.113549.1.1.5"] = HashAlgorithmName.SHA1,
        ["1.2.840.113549.1.1.11"] = HashAlgorithmName.SHA256,
        ["1.2.840.113549.1.1.12"] = HashAlgorithmName.SHA384,
        ["1.2.840.113549.1.1.13"] = HashAlgorithmName.SHA512
    };

    private static readonly Dictionary<string, HashAlgorithmName> EcdsaAlgorithms = new(StringComparer.Ordinal)
    {
        ["1.2.840.10045.4.1"] = HashAlgorithmName.SHA1,
        ["1.2.840.10045.4.3.2"] = HashAlgorithmName.SHA256,
        ["1.2.840.10045.4.3.3"] = HashAlgorithmName.SHA384,
        ["1.2.840.10045.4.3.4"] = HashAlgorithmName.SHA512
    };

    private static readonly Dictionary<string, HashAlgorithmName> DigestAlgorithms = new(StringComparer.Ordinal)
    {
        [Sha1Oid] = HashAlgorithmName.SHA1,
        [Sha256Oid] = HashAlgorithmName.SHA256,
        [Sha384Oid] = HashAlgorithmName.SHA384,
        [Sha512Oid] = HashAlgorithmName.SHA512
    };

    internal sealed record AlgorithmIdentifier(string Oid, ReadOnlyMemory<byte>? Parameters);

    internal static AlgorithmIdentifier ReadAlgorithmIdentifier(AsnReader reader)
    {
        var sequence = reader.ReadSequence();
        var oid = sequence.ReadObjectIdentifier();
        ReadOnlyMemory<byte>? parameters = sequence.HasData ? sequence.ReadEncodedValue() : null;
        sequence.ThrowIfNotEmpty();
        return new AlgorithmIdentifier(oid, parameters);
    }

    internal static DateTimeOffset ReadTime(AsnReader reader)
    {
        var tag = reader.PeekTag();
        if (tag.HasSameClassAndValue(Asn1Tag.UtcTime))
        {
            return reader.ReadUtcTime(2049);
        }

        return reader.ReadGeneralizedTime();
    }

    internal static bool TryGetDigestAlgorithm(string oid, out HashAlgorithmName hashAlgorithm) =>
        DigestAlgorithms.TryGetValue(oid, out hashAlgorithm);

    internal static byte[] Hash(HashAlgorithmName hashAlgorithm, ReadOnlySpan<byte> data)
    {
        if (hashAlgorithm == HashAlgorithmName.SHA1)
        {
            return SHA1.HashData(data);
        }

        if (hashAlgorithm == HashAlgorithmName.SHA384)
        {
            return SHA384.HashData(data);
        }

        if (hashAlgorithm == HashAlgorithmName.SHA512)
        {
            return SHA512.HashData(data);
        }

        return SHA256.HashData(data);
    }

    internal static ReadOnlySpan<byte> TrimSerial(ReadOnlySpan<byte> serial)
    {
        var start = 0;
        while (start < serial.Length - 1 && serial[start] == 0)
        {
            start++;
        }

        return serial[start..];
    }

    internal static bool SerialEquals(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right) =>
        TrimSerial(left).SequenceEqual(TrimSerial(right));

    internal static bool NamesEqual(ReadOnlySpan<byte> rawName, X500DistinguishedName expected)
    {
        if (rawName.SequenceEqual(expected.RawData))
        {
            return true;
        }

        try
        {
            var actual = new X500DistinguishedName(rawName.ToArray());
            return string.Equals(
                CertificateChainAnalyzer.NormalizeDistinguishedName(actual),
                CertificateChainAnalyzer.NormalizeDistinguishedName(expected),
                StringComparison.Ordinal);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    internal static bool VerifySignature(
        X509Certificate2 signer,
        AlgorithmIdentifier algorithm,
        ReadOnlySpan<byte> signedData,
        ReadOnlySpan<byte> signature)
    {
        try
        {
            if (RsaPkcs1Algorithms.TryGetValue(algorithm.Oid, out var rsaHash))
            {
                using var rsa = signer.GetRSAPublicKey();
                return rsa is not null && rsa.VerifyData(signedData, signature, rsaHash, RSASignaturePadding.Pkcs1);
            }

            if (string.Equals(algorithm.Oid, RsaPssOid, StringComparison.Ordinal))
            {
                if (!TryReadPssHash(algorithm.Parameters, out var pssHash))
                {
                    return false;
                }

                using var rsa = signer.GetRSAPublicKey();
                return rsa is not null && rsa.VerifyData(signedData, signature, pssHash, RSASignaturePadding.Pss);
            }

            if (EcdsaAlgorithms.TryGetValue(algorithm.Oid, out var ecdsaHash))
            {
                using var ecdsa = signer.GetECDsaPublicKey();
                return ecdsa is not null &&
                       ecdsa.VerifyData(signedData, signature, ecdsaHash, DSASignatureFormat.Rfc3279DerSequence);
            }
        }
        catch (CryptographicException)
        {
            return false;
        }

        return false;
    }

    private static bool TryReadPssHash(ReadOnlyMemory<byte>? parameters, out HashAlgorithmName hashAlgorithm)
    {
        hashAlgorithm = HashAlgorithmName.SHA1;
        if (parameters is not { } encoded)
        {
            return false;
        }

        try
        {
            var sequence = new AsnReader(encoded, AsnEncodingRules.DER).ReadSequence();
            var hashOid = Sha1Oid;
            var mgfHashOid = Sha1Oid;
            var saltLength = 20;

            var hashTag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
            if (sequence.HasData && sequence.PeekTag().HasSameClassAndValue(hashTag))
            {
                hashOid = ReadAlgorithmIdentifier(sequence.ReadSequence(hashTag)).Oid;
            }

            var mgfTag = new Asn1Tag(TagClass.ContextSpecific, 1, true);
            if (sequence.HasData && sequence.PeekTag().HasSameClassAndValue(mgfTag))
            {
                var mgf = ReadAlgorithmIdentifier(sequence.ReadSequence(mgfTag));
                if (!string.Equals(mgf.Oid, Mgf1Oid, StringComparison.Ordinal) || mgf.Parameters is not { } mgfParameters)
                {
                    return false;
                }

                mgfHashOid = ReadAlgorithmIdentifier(new AsnReader(mgfParameters, AsnEncodingRules.DER)).Oid;
            }

            var saltTag = new Asn1Tag(TagClass.ContextSpecific, 2, true);
            if (sequence.HasData && sequence.PeekTag().HasSameClassAndValue(saltTag))
            {
                if (!sequence.ReadSequence(saltTag).TryReadInt32(out saltLength))
                {
                    return false;
                }
            }

            if (!string.Equals(hashOid, mgfHashOid, StringComparison.Ordinal) ||
                !DigestAlgorithms.TryGetValue(hashOid, out hashAlgorithm))
            {
                return false;
            }

            return saltLength == Hash(hashAlgorithm, ReadOnlySpan<byte>.Empty).Length;
        }
        catch (AsnContentException)
        {
            return false;
        }
    }
}
