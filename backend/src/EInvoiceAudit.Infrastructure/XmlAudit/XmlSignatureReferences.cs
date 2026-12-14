using System.Security.Cryptography.Xml;
using System.Xml;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public static class XmlSignatureReferences
{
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

    public static bool TryGetSameDocumentId(string? uri, out string id)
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

    public static bool UsesOnlyDigestPreservingTransforms(Reference reference)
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

    public static XmlElement? FindUniqueElementById(XmlDocument document, string id)
    {
        if (!IsSafeId(id))
        {
            return null;
        }

        XmlElement? match = null;
        foreach (var element in Descendants(document))
        {
            if (!HasId(element, id))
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

    public static bool IsSelfOrDescendantOf(XmlNode node, XmlNode ancestor)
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

    public static bool IsSafeId(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasId(XmlElement element, string id)
    {
        foreach (var name in IdAttributeNames)
        {
            if (string.Equals(element.GetAttribute(name), id, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<XmlElement> Descendants(XmlNode root)
    {
        var stack = new Stack<XmlNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            for (var child = node.LastChild; child is not null; child = child.PreviousSibling)
            {
                if (child is XmlElement element)
                {
                    stack.Push(element);
                }
            }

            if (node is XmlElement current)
            {
                yield return current;
            }
        }
    }
}

public sealed class InvoiceSignedXml : SignedXml
{
    public InvoiceSignedXml(XmlDocument document)
        : base(document)
    {
    }

    public override XmlElement? GetIdElement(XmlDocument? document, string idValue) =>
        document is null ? null : XmlSignatureReferences.FindUniqueElementById(document, idValue);
}
