namespace EInvoiceAudit.Application.Common.Models;

public static class CashRegisterInvoiceClassifier
{
    public const int SerialMarkerIndex = 3;
    public const char SerialMarker = 'M';

    private static readonly string[] CashRegisterMccqtPrefixes = { "M1-", "M2-" };

    public static bool IsCashRegister(string? serialCode, string? mccqt) =>
        HasCashRegisterSerialMarker(serialCode) || HasCashRegisterMccqt(mccqt);

    public static bool HasCashRegisterSerialMarker(string? serialCode)
    {
        var normalized = serialCode?.Trim();
        return normalized is { Length: > SerialMarkerIndex } &&
            char.ToUpperInvariant(normalized[SerialMarkerIndex]) == SerialMarker;
    }

    public static bool HasCashRegisterMccqt(string? mccqt)
    {
        var normalized = mccqt?.Trim();
        return !string.IsNullOrEmpty(normalized) &&
            CashRegisterMccqtPrefixes.Any(prefix => normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }
}
