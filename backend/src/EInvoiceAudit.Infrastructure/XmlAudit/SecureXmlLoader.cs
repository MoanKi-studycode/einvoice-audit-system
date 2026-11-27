using System.Xml;
using EInvoiceAudit.Domain.Exceptions;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

/// <summary>
/// Single entry point for loading untrusted XML (AGENTS.md §4.1): DTD prohibited, no resolver,
/// entity/document size caps, and <c>PreserveWhitespace = true</c> for C14N digest integrity.
/// </summary>
public static class SecureXmlLoader
{
    private const int DoctypeProbeBytes = 4096;

    public static XmlReaderSettings CreateReaderSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 1024,
        MaxCharactersInDocument = 10_000_000,
        CloseInput = false
    };

    public static XmlDocument Load(byte[] content)
    {
        if (content is null || content.Length == 0)
        {
            throw new DomainException("INVALID_XML_FORMAT", "XML content is empty.", 400);
        }

        if (ContainsDoctypeDeclaration(content))
        {
            throw new SecurityValidationException(
                "XML_DTD_PROHIBITED",
                "DOCTYPE / ENTITY declarations are prohibited (XXE and XML bomb protection).");
        }

        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            using var reader = XmlReader.Create(stream, CreateReaderSettings());
            document.Load(reader);
        }
        catch (XmlException ex) when (ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase))
        {
            throw new SecurityValidationException(
                "XML_DTD_PROHIBITED",
                "DOCTYPE / DTD processing is prohibited (XXE and XML bomb protection).",
                ex);
        }
        catch (XmlException ex)
        {
            throw new DomainException("INVALID_XML_FORMAT", $"XML document is malformed: {ex.Message}", 400, innerException: ex);
        }

        return document;
    }

    private static bool ContainsDoctypeDeclaration(byte[] content)
    {
        var probe = content.AsSpan(0, Math.Min(content.Length, DoctypeProbeBytes));
        return probe.IndexOf("<!DOCTYPE"u8) >= 0 ||
               probe.IndexOf("<!doctype"u8) >= 0 ||
               probe.IndexOf("<!ENTITY"u8) >= 0;
    }
}
