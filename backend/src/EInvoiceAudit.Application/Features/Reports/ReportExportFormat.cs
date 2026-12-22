namespace EInvoiceAudit.Application.Features.Reports;

public enum ReportExportFormat
{
    STANDARD,
    VAT_RATE_SUMMARY,
    LINE_ITEMS
}

public static class ReportExportFormats
{
    public static bool TryParse(string? value, out ReportExportFormat format)
    {
        format = ReportExportFormat.STANDARD;
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        foreach (var candidate in Enum.GetValues<ReportExportFormat>())
        {
            if (string.Equals(candidate.ToString(), value, StringComparison.Ordinal))
            {
                format = candidate;
                return true;
            }
        }

        return false;
    }

    public static bool RequiresUnmaskedData(this ReportExportFormat format) => format != ReportExportFormat.STANDARD;
}
