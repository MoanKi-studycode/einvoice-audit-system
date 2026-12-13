using System.Text;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.Invoices;

public static class InvoiceSearch
{
    public const string LikeEscapeCharacter = "\\";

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
        return invoices.Where(i => EF.Functions.Like(i.SearchText, pattern, LikeEscapeCharacter));
    }
}
