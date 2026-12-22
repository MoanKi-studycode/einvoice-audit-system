using System.Globalization;
using System.Text.Json;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Common.Models;

public sealed record CompanySettings(
    decimal RoundingTolerance = 1m,
    decimal PriceSpikeThresholdPct = CompanySettings.DefaultPriceSpikeThresholdPct,
    IReadOnlyList<int>? CertExpiryAlertDays = null,
    bool MaskSensitiveFieldsForOwner = true)
{
    public const decimal DefaultPriceSpikeThresholdPct = 30m;
    public const string TimeFormat = "HH:mm";
    public const string DateFormat = "yyyy-MM-dd";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public static readonly int[] DefaultCertExpiryAlertDays = { 30, 14, 7 };

    public RiskSettings Risk { get; init; } = RiskSettings.Default;

    public VatMethod? VatMethod { get; init; }

    public VatMethod EffectiveVatMethod => VatMethod ?? Domain.Enums.VatMethod.DEDUCTION;

    public IReadOnlyList<int> EffectiveCertExpiryAlertDays =>
        CertExpiryAlertDays is { Count: > 0 }
            ? CertExpiryAlertDays.Where(d => d > 0).Distinct().OrderByDescending(d => d).ToArray()
            : DefaultCertExpiryAlertDays;

    public static CompanySettings Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return CreateDefault();
        }

        try
        {
            var raw = JsonSerializer.Deserialize<RawCompanySettings>(json, JsonOptions);
            if (raw is null)
            {
                return CreateDefault();
            }

            return new CompanySettings(
                RoundingTolerance: raw.RoundingTolerance is >= 0m ? raw.RoundingTolerance.Value : 1m,
                PriceSpikeThresholdPct: raw.PriceSpikeThresholdPct is > 0m ? raw.PriceSpikeThresholdPct.Value : DefaultPriceSpikeThresholdPct,
                CertExpiryAlertDays: raw.CertExpiryAlertDays is { Count: > 0 }
                    ? raw.CertExpiryAlertDays.Where(d => d > 0).Distinct().OrderByDescending(d => d).ToArray()
                    : DefaultCertExpiryAlertDays,
                MaskSensitiveFieldsForOwner: raw.MaskSensitiveFieldsForOwner ?? true)
            {
                Risk = ParseRisk(raw),
                VatMethod = ParseVatMethod(raw.VatMethod)
            };
        }
        catch (JsonException)
        {
            return CreateDefault();
        }
    }

    public string ToJson()
    {
        var payload = new
        {
            roundingTolerance = RoundingTolerance,
            priceSpikeThresholdPct = PriceSpikeThresholdPct,
            certExpiryAlertDays = EffectiveCertExpiryAlertDays,
            maskSensitiveFieldsForOwner = MaskSensitiveFieldsForOwner,
            cashlessThresholdVnd = Risk.CashlessThresholdVnd,
            workingWeek = Risk.WorkingWeek.ToString(),
            publicHolidays = Risk.PublicHolidays.Select(d => d.ToString(DateFormat, CultureInfo.InvariantCulture)),
            replacedAdjustedRatioThresholdPct = Risk.ReplacedAdjustedRatioThresholdPct,
            officeHoursStart = Risk.OfficeHoursStart.ToString(TimeFormat, CultureInfo.InvariantCulture),
            officeHoursEnd = Risk.OfficeHoursEnd.ToString(TimeFormat, CultureInfo.InvariantCulture),
            offHoursRatioThresholdPct = Risk.OffHoursRatioThresholdPct,
            vatMethod = VatMethod?.ToString()
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static CompanySettings CreateDefault() => new(CertExpiryAlertDays: DefaultCertExpiryAlertDays);

    private static RiskSettings ParseRisk(RawCompanySettings raw)
    {
        var defaults = RiskSettings.Default;
        var officeStart = ParseTime(raw.OfficeHoursStart) ?? defaults.OfficeHoursStart;
        var officeEnd = ParseTime(raw.OfficeHoursEnd) ?? defaults.OfficeHoursEnd;
        if (officeStart >= officeEnd)
        {
            (officeStart, officeEnd) = (defaults.OfficeHoursStart, defaults.OfficeHoursEnd);
        }

        return new RiskSettings
        {
            CashlessThresholdVnd = raw.CashlessThresholdVnd is > 0m ? raw.CashlessThresholdVnd.Value : defaults.CashlessThresholdVnd,
            WorkingWeek = Enum.TryParse<WorkingWeek>(raw.WorkingWeek, out var week) && Enum.IsDefined(week) ? week : defaults.WorkingWeek,
            PublicHolidays = (raw.PublicHolidays ?? new List<string?>())
                .Select(ParseDate)
                .OfType<DateOnly>()
                .Distinct()
                .Order()
                .ToArray(),
            ReplacedAdjustedRatioThresholdPct = PercentOr(raw.ReplacedAdjustedRatioThresholdPct, defaults.ReplacedAdjustedRatioThresholdPct),
            OfficeHoursStart = officeStart,
            OfficeHoursEnd = officeEnd,
            OffHoursRatioThresholdPct = PercentOr(raw.OffHoursRatioThresholdPct, defaults.OffHoursRatioThresholdPct)
        };
    }

    public static VatMethod? TryParseVatMethod(string? value) =>
        value is not null &&
        !int.TryParse(value, out _) &&
        Enum.TryParse<VatMethod>(value, ignoreCase: false, out var method) &&
        Enum.IsDefined(method)
            ? method
            : null;

    private static VatMethod? ParseVatMethod(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.String } element ? TryParseVatMethod(element.GetString()) : null;

    private static decimal PercentOr(decimal? value, decimal fallback) =>
        value is > 0m and <= 100m ? value.Value : fallback;

    private static TimeOnly? ParseTime(string? value) =>
        TimeOnly.TryParseExact(value, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    private static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private sealed class RawCompanySettings
    {
        public decimal? RoundingTolerance { get; set; }
        public decimal? PriceSpikeThresholdPct { get; set; }
        public List<int>? CertExpiryAlertDays { get; set; }
        public bool? MaskSensitiveFieldsForOwner { get; set; }
        public decimal? CashlessThresholdVnd { get; set; }
        public string? WorkingWeek { get; set; }
        public List<string?>? PublicHolidays { get; set; }
        public decimal? ReplacedAdjustedRatioThresholdPct { get; set; }
        public string? OfficeHoursStart { get; set; }
        public string? OfficeHoursEnd { get; set; }
        public decimal? OffHoursRatioThresholdPct { get; set; }
        public JsonElement? VatMethod { get; set; }
    }
}
