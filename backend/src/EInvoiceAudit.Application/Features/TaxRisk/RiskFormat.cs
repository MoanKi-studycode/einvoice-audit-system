using System.Globalization;

namespace EInvoiceAudit.Application.Features.TaxRisk;

internal static class RiskFormat
{
    private static readonly NumberFormatInfo VietnameseNumbers = new() { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };

    public static string Money(decimal value) => value.ToString("#,##0.##", VietnameseNumbers) + " đồng";

    public static string Percent(decimal value) => value.ToString("#,##0.##", VietnameseNumbers) + "%";

    public static string Count(long value) => value.ToString("#,##0", VietnameseNumbers);

    public static string Number(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Date(DateOnly value) => value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static string IsoDate(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
