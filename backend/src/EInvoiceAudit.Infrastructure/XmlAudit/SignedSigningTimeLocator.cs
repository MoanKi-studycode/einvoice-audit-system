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
            .Where(element => signedTargets.Any(target => XmlSignatureReferences.IsSelfOrDescendantOf(element, target)))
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
        var signedXml = new InvoiceSignedXml(document);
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
                !XmlSignatureReferences.TryGetSameDocumentId(reference.Uri, out var id) ||
                !XmlSignatureReferences.UsesOnlyDigestPreservingTransforms(reference))
            {
                continue;
            }

            var target = XmlSignatureReferences.FindUniqueElementById(document, id);
            if (target is not null && !XmlSignatureReferences.IsSelfOrDescendantOf(signatureElement, target))
            {
                targets.Add(target);
            }
        }

        return targets;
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
