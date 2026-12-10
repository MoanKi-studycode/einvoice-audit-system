using System.Security.Cryptography;
using System.Security.Cryptography.Xml;
using System.Xml;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public enum SigningTimeCoverage
{
    Signed,
    NotSigned,
    Missing,
    Ambiguous
}

public sealed record SigningTimeLocation(
    SigningTimeCoverage Coverage,
    string? SignedValue,
    string? FirstUnsignedValue,
    int UnsignedCount)
{
    public static SigningTimeLocation Missing { get; } = new(SigningTimeCoverage.Missing, null, null, 0);
}

public static class SignedSigningTimeLocator
{
    private const string SigningTimeLocalName = "SigningTime";
    private const string SameDocumentReferencePrefix = "#";
    private const string XPointerReferencePrefix = "#xpointer(";

    private static readonly string[] IdAttributeNames = { "Id", "ID", "id" };

    private static readonly HashSet<string> DigestPreservingTransforms = new(StringComparer.Ordinal)
    {
        SignedXml.XmlDsigC14NTransformUrl,
        SignedXml.XmlDsigC14NWithCommentsTransformUrl,
        SignedXml.XmlDsigExcC14NTransformUrl,
        SignedXml.XmlDsigExcC14NWithCommentsTransformUrl,
        SignedXml.XmlDsigEnvelopedSignatureTransformUrl
    };

    public static SigningTimeLocation Locate(XmlDocument document, XmlElement signatureElement)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(signatureElement);

        var signingTimeElements = DescendantsByLocalName(signatureElement, SigningTimeLocalName).ToList();
        if (signingTimeElements.Count == 0)
        {
            return SigningTimeLocation.Missing;
        }

        var signedTargets = ResolveSignedTargets(document, signatureElement);
        var signed = signingTimeElements
            .Where(element => signedTargets.Any(target => IsSelfOrDescendantOf(element, target)))
            .ToList();
        var unsigned = signingTimeElements.Except(signed).ToList();
        var firstUnsignedValue = unsigned.Count > 0 ? TextOf(unsigned[0]) : null;

        if (signed.Count == 0)
        {
            return new SigningTimeLocation(SigningTimeCoverage.NotSigned, null, firstUnsignedValue, unsigned.Count);
        }

        var distinctSignedValues = signed.Select(TextOf).Distinct(StringComparer.Ordinal).ToList();
        if (distinctSignedValues.Count > 1)
        {
            return new SigningTimeLocation(SigningTimeCoverage.Ambiguous, null, firstUnsignedValue, unsigned.Count);
        }

        return new SigningTimeLocation(SigningTimeCoverage.Signed, distinctSignedValues[0], firstUnsignedValue, unsigned.Count);
    }

    private static List<XmlElement> ResolveSignedTargets(XmlDocument document, XmlElement signatureElement)
    {
        var signedXml = new SignedXml(document);
        try
        {
            signedXml.LoadXml(signatureElement);
        }
        catch (CryptographicException)
        {
            return new List<XmlElement>();
        }

        var targets = new List<XmlElement>();
        foreach (var item in signedXml.SignedInfo?.References ?? new System.Collections.ArrayList())
        {
            if (item is not Reference reference ||
                !TryGetSameDocumentId(reference.Uri, out var id) ||
                !UsesOnlyDigestPreservingTransforms(reference))
            {
                continue;
            }

            var target = FindUniqueElementById(document, id);
            if (target is not null && !IsSelfOrDescendantOf(signatureElement, target))
            {
                targets.Add(target);
            }
        }

        return targets;
    }

    private static bool TryGetSameDocumentId(string? uri, out string id)
    {
        id = string.Empty;
        if (string.IsNullOrEmpty(uri) ||
            uri.Length <= SameDocumentReferencePrefix.Length ||
            !uri.StartsWith(SameDocumentReferencePrefix, StringComparison.Ordinal) ||
            uri.StartsWith(XPointerReferencePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        id = uri[SameDocumentReferencePrefix.Length..];
        return true;
    }

    private static bool UsesOnlyDigestPreservingTransforms(Reference reference)
    {
        var transforms = reference.TransformChain;
        for (var index = 0; index < transforms.Count; index++)
        {
            var algorithm = transforms[index].Algorithm;
            if (algorithm is null || !DigestPreservingTransforms.Contains(algorithm))
            {
                return false;
            }
        }

        return true;
    }

    private static XmlElement? FindUniqueElementById(XmlDocument document, string id)
    {
        XmlElement? match = null;
        foreach (var element in DescendantsByPredicate(document, _ => true))
        {
            if (!IdAttributeNames.Any(name => string.Equals(element.GetAttribute(name), id, StringComparison.Ordinal)))
            {
                continue;
            }

            if (match is not null)
            {
                return null;
            }

            match = element;
        }

        return match;
    }

    private static bool IsSelfOrDescendantOf(XmlNode node, XmlNode ancestor)
    {
        for (XmlNode? current = node; current is not null; current = current.ParentNode)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private static string TextOf(XmlElement element) => element.InnerText.Trim();

    private static IEnumerable<XmlElement> DescendantsByLocalName(XmlNode root, string localName) =>
        DescendantsByPredicate(root, element => element.LocalName == localName);

    private static IEnumerable<XmlElement> DescendantsByPredicate(XmlNode root, Func<XmlElement, bool> predicate)
    {
        foreach (XmlNode child in root.ChildNodes)
        {
            if (child is not XmlElement element)
            {
                continue;
            }

            if (predicate(element))
            {
                yield return element;
            }

            foreach (var nested in DescendantsByPredicate(element, predicate))
            {
                yield return nested;
            }
        }
    }
}
