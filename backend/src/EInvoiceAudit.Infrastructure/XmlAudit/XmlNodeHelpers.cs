using System.Security.Cryptography.Xml;
using System.Xml;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

/// <summary>
/// Namespace-agnostic navigation helpers (Vietnamese invoice XML usually has no namespace,
/// but vendors sometimes add or reset one, e.g. <c>xmlns=""</c> inside <c>SignatureProperties</c>).
/// </summary>
public static class XmlNodeHelpers
{
    public static XmlElement? Child(XmlNode? parent, string localName)
    {
        if (parent is null)
        {
            return null;
        }

        foreach (XmlNode node in parent.ChildNodes)
        {
            if (node is XmlElement element && element.LocalName == localName)
            {
                return element;
            }
        }

        return null;
    }

    public static IEnumerable<XmlElement> Children(XmlNode? parent, string localName)
    {
        if (parent is null)
        {
            yield break;
        }

        foreach (XmlNode node in parent.ChildNodes)
        {
            if (node is XmlElement element && element.LocalName == localName)
            {
                yield return element;
            }
        }
    }

    public static string? Text(XmlNode? parent, string localName)
    {
        var value = Child(parent, localName)?.InnerText?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    public static XmlElement? FindDescendant(XmlNode? root, string localName)
    {
        if (root is null)
        {
            return null;
        }

        foreach (XmlNode node in root.ChildNodes)
        {
            if (node is not XmlElement element)
            {
                continue;
            }

            if (element.LocalName == localName)
            {
                return element;
            }

            var nested = FindDescendant(element, localName);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    /// <summary>Locates <c>&lt;HDon&gt;</c> as document root or nested under <c>&lt;TDiep&gt;&lt;DLieu&gt;</c>.</summary>
    public static XmlElement? FindInvoiceRoot(XmlDocument document)
    {
        var root = document.DocumentElement;
        if (root is null)
        {
            return null;
        }

        if (root.LocalName == "HDon")
        {
            return root;
        }

        if (root.LocalName == "TDiep")
        {
            var nested = Child(Child(root, "DLieu"), "HDon");
            if (nested is not null)
            {
                return nested;
            }
        }

        return FindDescendant(root, "HDon");
    }

    public static XmlElement? FindSignature(XmlNode? container)
    {
        XmlElement? fallback = null;
        foreach (var element in Children(container, "Signature"))
        {
            if (element.NamespaceURI == SignedXml.XmlDsigNamespaceUrl)
            {
                return element;
            }

            fallback ??= element;
        }

        return fallback;
    }
}
