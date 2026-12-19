namespace EInvoiceAudit.Application.Common.Models;

public enum WorkingWeek
{
    MON_FRI,
    MON_SAT
}

public sealed record RiskSettings
{
    public static readonly RiskSettings Default = new();

    public decimal CashlessThresholdVnd { get; init; } = 5_000_000m;
    public WorkingWeek WorkingWeek { get; init; } = WorkingWeek.MON_FRI;
    public IReadOnlyList<DateOnly> PublicHolidays { get; init; } = Array.Empty<DateOnly>();
    public decimal ReplacedAdjustedRatioThresholdPct { get; init; } = 25m;
    public TimeOnly OfficeHoursStart { get; init; } = new(8, 0);
    public TimeOnly OfficeHoursEnd { get; init; } = new(17, 30);
    public decimal OffHoursRatioThresholdPct { get; init; } = 50m;
}
