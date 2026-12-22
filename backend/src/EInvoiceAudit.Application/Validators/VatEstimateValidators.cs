using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.VatEstimate;
using FluentValidation;

namespace EInvoiceAudit.Application.Validators;

public sealed class VatEstimateQueryValidator : AbstractValidator<VatEstimateQuery>
{
    public const int MinYear = 2000;
    public const int MaxYear = 2100;
    public const int MaxPageSize = 100;
    public const decimal MaxCarriedForwardVnd = 1_000_000_000_000_000m;

    public VatEstimateQueryValidator()
    {
        RuleFor(x => x.Year)
            .NotNull().WithMessage("Vui lòng chọn năm.")
            .InclusiveBetween(MinYear, MaxYear).WithMessage("Năm phải từ {From} đến {To}.");

        RuleFor(x => x.PeriodType)
            .NotNull().WithMessage("Vui lòng chọn loại kỳ (tháng, quý hoặc năm).")
            .IsInEnum().WithMessage("Loại kỳ không hợp lệ.");

        RuleFor(x => x.Period)
            .NotNull().WithMessage("Vui lòng chọn tháng.")
            .InclusiveBetween(1, 12).WithMessage("Tháng phải từ 1 đến 12.")
            .When(x => x.PeriodType == VatPeriodType.MONTH);

        RuleFor(x => x.Period)
            .NotNull().WithMessage("Vui lòng chọn quý.")
            .InclusiveBetween(1, 4).WithMessage("Quý phải từ 1 đến 4.")
            .When(x => x.PeriodType == VatPeriodType.QUARTER);

        RuleFor(x => x.Period)
            .Null().WithMessage("Kỳ theo năm không dùng tham số tháng hoặc quý.")
            .When(x => x.PeriodType == VatPeriodType.YEAR);

        RuleFor(x => x.VatCarriedForwardVnd)
            .GreaterThanOrEqualTo(0m).WithMessage("Thuế GTGT kỳ trước chuyển sang không được âm.")
            .LessThanOrEqualTo(MaxCarriedForwardVnd).WithMessage("Thuế GTGT kỳ trước chuyển sang quá lớn.");

        RuleFor(x => x.Group)
            .IsInEnum().WithMessage("Nhóm hóa đơn không hợp lệ.");

        RuleFor(x => x.Page)
            .GreaterThanOrEqualTo(1).WithMessage("Số trang phải từ 1 trở lên.");

        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, MaxPageSize).WithMessage("Số dòng mỗi trang phải từ {From} đến {To}.");
    }
}
