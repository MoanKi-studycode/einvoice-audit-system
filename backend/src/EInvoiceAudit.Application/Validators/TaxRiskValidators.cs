using EInvoiceAudit.Application.DTOs;
using FluentValidation;

namespace EInvoiceAudit.Application.Validators;

public sealed class TaxRiskRadarQueryValidator : AbstractValidator<TaxRiskRadarQuery>
{
    public const int MaxPageSize = 100;

    public TaxRiskRadarQueryValidator()
    {
        RuleFor(x => x.Page)
            .GreaterThanOrEqualTo(1).WithMessage("Số trang phải từ 1 trở lên.");
        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, MaxPageSize).WithMessage("Số dòng mỗi trang phải từ {From} đến {To}.");
    }
}

public sealed class UpdateRiskThresholdsRequestValidator : AbstractValidator<UpdateRiskThresholdsRequest>
{
    public const decimal MaxCashlessThresholdVnd = 1_000_000_000m;
    public const int MaxPublicHolidays = 200;

    public UpdateRiskThresholdsRequestValidator()
    {
        RuleFor(x => x.CashlessThresholdVnd)
            .NotNull().WithMessage("Vui lòng nhập ngưỡng thanh toán tiền mặt.")
            .GreaterThan(0m).WithMessage("Ngưỡng thanh toán tiền mặt phải lớn hơn 0.")
            .LessThanOrEqualTo(MaxCashlessThresholdVnd).WithMessage("Ngưỡng thanh toán tiền mặt không được vượt quá 1 tỷ đồng.");

        RuleFor(x => x.WorkingWeek)
            .NotNull().WithMessage("Vui lòng chọn lịch làm việc.")
            .IsInEnum().WithMessage("Lịch làm việc không hợp lệ.");

        RuleFor(x => x.PublicHolidays)
            .NotNull().WithMessage("Thiếu danh sách ngày nghỉ lễ.")
            .Must(days => days is null || days.Count <= MaxPublicHolidays)
            .WithMessage($"Danh sách ngày nghỉ lễ không được vượt quá {MaxPublicHolidays} ngày.");

        RuleFor(x => x.ReplacedAdjustedRatioThresholdPct)
            .NotNull().WithMessage("Vui lòng nhập ngưỡng tỷ lệ thay thế, điều chỉnh.")
            .Must(BeValidPercent).WithMessage("Ngưỡng tỷ lệ thay thế, điều chỉnh phải lớn hơn 0% và không quá 100%.");

        RuleFor(x => x.OffHoursRatioThresholdPct)
            .NotNull().WithMessage("Vui lòng nhập ngưỡng tỷ lệ ký ngoài giờ.")
            .Must(BeValidPercent).WithMessage("Ngưỡng tỷ lệ ký ngoài giờ phải lớn hơn 0% và không quá 100%.");

        RuleFor(x => x.OfficeHoursStart)
            .NotNull().WithMessage("Vui lòng chọn giờ bắt đầu làm việc.")
            .Must(BeWholeMinute).WithMessage("Giờ làm việc chỉ tính đến phút.");

        RuleFor(x => x.OfficeHoursEnd)
            .NotNull().WithMessage("Vui lòng chọn giờ kết thúc làm việc.")
            .Must(BeWholeMinute).WithMessage("Giờ làm việc chỉ tính đến phút.")
            .GreaterThan(x => x.OfficeHoursStart).WithMessage("Giờ kết thúc phải sau giờ bắt đầu.")
            .When(x => x.OfficeHoursStart.HasValue, ApplyConditionTo.CurrentValidator);
    }

    private static bool BeValidPercent(decimal? value) => value is null or (> 0m and <= 100m);

    private static bool BeWholeMinute(TimeOnly? value) => value is not { } time || time.Ticks % TimeSpan.TicksPerMinute == 0;
}
