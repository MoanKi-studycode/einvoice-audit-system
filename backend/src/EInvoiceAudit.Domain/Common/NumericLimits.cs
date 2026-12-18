using EInvoiceAudit.Domain.Exceptions;

namespace EInvoiceAudit.Domain.Common;

public static class NumericLimits
{
    public const string OutOfRangeErrorCode = "INVOICE_AMOUNT_OUT_OF_RANGE";
    public const decimal MaxAmount = 9_999_999_999_999_999.99m;
    public const decimal MaxQuantity = 999_999_999_999.999999m;
    public const decimal MaxExchangeRate = 99_999_999_999_999.9999m;
    public const decimal MaxVatPercent = 1_000m;

    public static bool IsStorable(decimal value, decimal limit) =>
        Math.Abs(Math.Round(value, limit.Scale, MidpointRounding.AwayFromZero)) <= limit;

    public static decimal EnsureStorable(decimal value, decimal limit, string fieldName) =>
        IsStorable(value, limit) ? value : throw OutOfRange(fieldName);

    public static DomainException OutOfRange(string fieldName) =>
        new(OutOfRangeErrorCode, $"The value of {fieldName} is larger than the system can store.", 400);
}
