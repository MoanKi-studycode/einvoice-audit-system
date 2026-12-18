using System.Text;
using System.Text.RegularExpressions;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Invoices;

public static partial class InvoiceSearch
{
    public const string LikeEscapeCharacter = "\\";

    [GeneratedRegex("^([0-9])([ck][0-9]{2}[a-z]{0,3})$", RegexOptions.CultureInvariant)]
    private static partial Regex FullSerialRegex();

    public static string NormalizeTerm(string? search)
    {
        var plain = VietnameseTextNormalizer.RemoveDiacritics(search).ToLowerInvariant();
        return string.Join(' ', plain.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public static string ToContainsPattern(string normalizedTerm)
    {
        var builder = new StringBuilder(normalizedTerm.Length + 2);
        builder.Append('%');
        foreach (var ch in normalizedTerm)
        {
            if (ch is '\\' or '%' or '_')
            {
                builder.Append('\\');
            }

            builder.Append(ch);
        }

        builder.Append('%');
        return builder.ToString();
    }

    public static IQueryable<Invoice> WhereMatchesSearch(this IQueryable<Invoice> invoices, string? search)
    {
        var term = NormalizeTerm(search);
        if (term.Length == 0)
        {
            return invoices;
        }

        var pattern = ToContainsPattern(term);
        var fullSerial = FullSerialRegex().Match(term);
        if (!fullSerial.Success)
        {
            return invoices.Where(i => EF.Functions.Like(i.SearchText, pattern, LikeEscapeCharacter));
        }

        var templateCode = fullSerial.Groups[1].Value;
        var serialPattern = fullSerial.Groups[2].Value.ToUpperInvariant() + "%";
        return invoices.Where(i =>
            EF.Functions.Like(i.SearchText, pattern, LikeEscapeCharacter) ||
            (i.TemplateCode == templateCode && EF.Functions.Like(i.SerialCode.ToUpper(), serialPattern)));
    }
}
