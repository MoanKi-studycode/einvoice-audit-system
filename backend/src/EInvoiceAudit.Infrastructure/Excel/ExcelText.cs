using ClosedXML.Excel;

namespace EInvoiceAudit.Infrastructure.Excel;

internal static class ExcelText
{
    public const string TextFormat = "@";
    public const string MoneyFormat = "#,##0";
    public const string DateFormat = "dd/mm/yyyy";

    private static readonly char[] FormulaPrefixes = { '=', '+', '-', '@', '\t', '\r' };

    public static void Write(IXLCell cell, string? value)
    {
        var text = value ?? string.Empty;
        cell.Style.NumberFormat.Format = TextFormat;
        cell.SetValue(text);
        if (text.Length > 0 && Array.IndexOf(FormulaPrefixes, text[0]) >= 0)
        {
            cell.Style.IncludeQuotePrefix = true;
        }
    }

    public static void Write(IXLCell cell, decimal? value, string format)
    {
        if (value is { } number)
        {
            cell.SetValue(number);
            cell.Style.NumberFormat.Format = format;
        }
    }

    public static void Write(IXLCell cell, DateOnly value)
    {
        cell.SetValue(value.ToDateTime(TimeOnly.MinValue));
        cell.Style.DateFormat.Format = DateFormat;
    }
}
