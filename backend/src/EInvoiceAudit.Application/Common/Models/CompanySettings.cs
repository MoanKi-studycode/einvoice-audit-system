using System.Text.Json;

namespace EInvoiceAudit.Application.Common.Models;

public sealed record CompanySettings(
    decimal RoundingTolerance = 1m,
    decimal PriceSpikeThresholdPct = 15m,
    IReadOnlyList<int>? CertExpiryAlertDays = null,
    bool MaskSensitiveFieldsForOwner = true)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public static readonly int[] DefaultCertExpiryAlertDays = { 30, 14, 7 };

    public IReadOnlyList<int> EffectiveCertExpiryAlertDays =>
        CertExpiryAlertDays is { Count: > 0 }
            ? CertExpiryAlertDays.Where(d => d > 0).Distinct().OrderByDescending(d => d).ToArray()
            : DefaultCertExpiryAlertDays;

    public static CompanySettings Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new CompanySettings(1m, 15m, DefaultCertExpiryAlertDays, true);
        }

        try
        {
            var raw = JsonSerializer.Deserialize<RawCompanySettings>(json, JsonOptions);
            if (raw is null)
            {
                return new CompanySettings(1m, 15m, DefaultCertExpiryAlertDays, true);
            }

            return new CompanySettings(
                RoundingTolerance: raw.RoundingTolerance is >= 0m ? raw.RoundingTolerance.Value : 1m,
                PriceSpikeThresholdPct: raw.PriceSpikeThresholdPct is > 0m ? raw.PriceSpikeThresholdPct.Value : 15m,
                CertExpiryAlertDays: raw.CertExpiryAlertDays is { Count: > 0 }
                    ? raw.CertExpiryAlertDays.Where(d => d > 0).Distinct().OrderByDescending(d => d).ToArray()
                    : DefaultCertExpiryAlertDays,
                MaskSensitiveFieldsForOwner: raw.MaskSensitiveFieldsForOwner ?? true);
        }
        catch (JsonException)
        {
            return new CompanySettings(1m, 15m, DefaultCertExpiryAlertDays, true);
        }
    }

    public string ToJson()
    {
        var payload = new
        {
            roundingTolerance = RoundingTolerance,
            priceSpikeThresholdPct = PriceSpikeThresholdPct,
            certExpiryAlertDays = EffectiveCertExpiryAlertDays,
            maskSensitiveFieldsForOwner = MaskSensitiveFieldsForOwner
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private sealed class RawCompanySettings
    {
        public decimal? RoundingTolerance { get; set; }
        public decimal? PriceSpikeThresholdPct { get; set; }
        public List<int>? CertExpiryAlertDays { get; set; }
        public bool? MaskSensitiveFieldsForOwner { get; set; }
    }
}
