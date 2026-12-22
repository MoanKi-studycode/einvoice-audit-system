using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.EmailSync;
using MimeKit;

namespace EInvoiceAudit.Infrastructure.Email;

public sealed class MimeKitAttachmentExtractor : IEmailAttachmentExtractor
{
    public const int MaxFileNameLength = 200;

    private static readonly Dictionary<string, string> ExtensionsByMimeType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["application/pdf"] = ".pdf",
        ["application/xml"] = ".xml",
        ["text/xml"] = ".xml",
        ["application/zip"] = ".zip",
        ["application/x-zip-compressed"] = ".zip"
    };

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase) { ".xml", ".pdf", ".zip" };

    private readonly EmailSyncOptions _options;

    public MimeKitAttachmentExtractor(EmailSyncOptions options)
    {
        _options = options;
    }

    public EmailAttachments Extract(byte[] rawMessage)
    {
        MimeMessage message;
        try
        {
            using var stream = new MemoryStream(rawMessage, writable: false);
            message = MimeMessage.Load(new ParserOptions { MaxMimeDepth = _options.MaxMimeDepth + 2 }, stream);
        }
        catch (FormatException ex)
        {
            throw new FormatException("The email could not be parsed.", ex);
        }

        var state = new State();
        if (!Walk(message.Body, 0, state))
        {
            return new EmailAttachments(Array.Empty<UploadFileInput>(), state.Ignored, EmailSyncErrorCodes.MessageTooComplexErrorCode);
        }

        if (state.Files.Count > _options.MaxAttachmentsPerMessage)
        {
            return new EmailAttachments(Array.Empty<UploadFileInput>(), state.Ignored, EmailSyncErrorCodes.TooManyAttachmentsErrorCode);
        }

        return new EmailAttachments(state.Files, state.Ignored, null);
    }

    private bool Walk(MimeEntity? entity, int depth, State state)
    {
        if (entity is null)
        {
            return true;
        }

        if (depth > _options.MaxMimeDepth)
        {
            return false;
        }

        switch (entity)
        {
            case Multipart multipart:
                foreach (var child in multipart)
                {
                    if (!Walk(child, depth + 1, state))
                    {
                        return false;
                    }
                }

                return true;

            case MessagePart { Message: { } inner }:
                return Walk(inner.Body, depth + 1, state);

            case MimePart part:
                Collect(part, state);
                return true;

            default:
                return true;
        }
    }

    private void Collect(MimePart part, State state)
    {
        var declaredName = SafeName(part.FileName);
        var extension = declaredName is null ? null : Path.GetExtension(declaredName);
        if (declaredName is null && ExtensionsByMimeType.TryGetValue(part.ContentType.MimeType, out var mimeExtension))
        {
            extension = mimeExtension;
            declaredName = $"dinh-kem-{state.Files.Count + 1}{mimeExtension}";
        }

        if (declaredName is null)
        {
            if (part.IsAttachment)
            {
                state.Ignored++;
            }

            return;
        }

        if (extension is null || !SupportedExtensions.Contains(extension))
        {
            state.Ignored++;
            return;
        }

        if (state.Files.Count >= _options.MaxAttachmentsPerMessage)
        {
            state.Files.Add(new UploadFileInput(declaredName, Array.Empty<byte>()));
            return;
        }

        using var content = new MemoryStream();
        part.Content?.DecodeTo(content);
        state.Files.Add(new UploadFileInput(UniqueName(declaredName, state.Files), content.ToArray()));
    }

    private static string? SafeName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var name = Path.GetFileName(fileName.Replace('\\', '/'));
        name = new string(name.Where(c => !char.IsControl(c) && c != '/' && c != ':').ToArray()).Trim().Trim('.');
        if (name.Length == 0)
        {
            return null;
        }

        if (name.Length > MaxFileNameLength)
        {
            var ext = Path.GetExtension(name);
            name = name[..(MaxFileNameLength - ext.Length)] + ext;
        }

        return name;
    }

    private static string UniqueName(string name, IReadOnlyCollection<UploadFileInput> existing)
    {
        if (existing.All(f => !string.Equals(f.FileName, name, StringComparison.OrdinalIgnoreCase)))
        {
            return name;
        }

        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 2; ; i++)
        {
            var candidate = $"{stem} ({i}){ext}";
            if (existing.All(f => !string.Equals(f.FileName, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }
    }

    private sealed class State
    {
        public List<UploadFileInput> Files { get; } = new();
        public int Ignored { get; set; }
    }
}
