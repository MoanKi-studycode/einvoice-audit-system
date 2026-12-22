using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Common;
using FluentValidation;

namespace EInvoiceAudit.Application.Validators;

public sealed class ManualKeyRequestValidator : AbstractValidator<ManualKeyRequest>
{
    public ManualKeyRequestValidator()
    {
        RuleFor(x => x.SellerTaxCode)
            .NotEmpty().WithMessage("Vui lòng nhập MST người bán.")
            .MaximumLength(14).WithMessage("Không được vượt quá {MaxLength} ký tự.")
            .Must(TaxCodeNormalizer.IsValidFormat)
            .WithMessage("MST người bán phải gồm 10 chữ số, dạng chi nhánh 10-3 hoặc 12 chữ số.");

        RuleFor(x => x.TemplateCode)
            .NotEmpty().WithMessage("Vui lòng nhập ký hiệu mẫu số.")
            .MaximumLength(10).WithMessage("Không được vượt quá {MaxLength} ký tự.");

        RuleFor(x => x.SerialCode)
            .NotEmpty().WithMessage("Vui lòng nhập ký hiệu hóa đơn.")
            .MaximumLength(20).WithMessage("Không được vượt quá {MaxLength} ký tự.");

        RuleFor(x => x.InvoiceNumber)
            .NotEmpty().WithMessage("Vui lòng nhập số hóa đơn.")
            .MaximumLength(20).WithMessage("Không được vượt quá {MaxLength} ký tự.");

        RuleFor(x => x.TotalAmount)
            .GreaterThanOrEqualTo(0m).WithMessage("Tổng tiền thanh toán không được âm.")
            .LessThanOrEqualTo(NumericLimits.MaxAmount).WithMessage("Tổng tiền thanh toán vượt quá mức hệ thống lưu được.");

        RuleFor(x => x.SellerName)
            .MaximumLength(255).WithMessage("Không được vượt quá {MaxLength} ký tự.")
            .When(x => x.SellerName is not null);

        RuleFor(x => x.LookupCode)
            .MaximumLength(100).WithMessage("Không được vượt quá {MaxLength} ký tự.")
            .When(x => x.LookupCode is not null);
    }
}

public sealed class SoftDeleteInvoiceRequestValidator : AbstractValidator<SoftDeleteInvoiceRequest>
{
    public SoftDeleteInvoiceRequestValidator()
    {
        RuleFor(x => x.Reason)
            .NotEmpty().WithMessage("Vui lòng nhập lý do xóa.")
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("Vui lòng nhập lý do xóa.")
            .MaximumLength(1000).WithMessage("Lý do xóa không được vượt quá {MaxLength} ký tự.");
    }
}

public sealed class ExportZipRequestValidator : AbstractValidator<ExportZipRequest>
{
    public ExportZipRequestValidator()
    {
        RuleFor(x => x.InvoiceIds)
            .NotNull().WithMessage("Vui lòng chọn hóa đơn cần xuất.")
            .NotEmpty().WithMessage("Vui lòng chọn ít nhất một hóa đơn.")
            .Must(ids => ids is null || ids.Count <= 500)
            .WithMessage("Mỗi gói ZIP chỉ được xuất tối đa 500 hóa đơn.");
    }
}

public sealed class UpdateCompanyRequestValidator : AbstractValidator<UpdateCompanyRequest>
{
    public UpdateCompanyRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Vui lòng nhập tên công ty.")
            .MaximumLength(255).WithMessage("Không được vượt quá {MaxLength} ký tự.");

        RuleFor(x => x.TaxCode)
            .NotEmpty().WithMessage("Vui lòng nhập MST công ty.")
            .MaximumLength(14).WithMessage("Không được vượt quá {MaxLength} ký tự.")
            .Must(TaxCodeNormalizer.IsValidFormat)
            .WithMessage("MST công ty phải gồm 10 chữ số, dạng chi nhánh 10-3 hoặc 12 chữ số.");

        RuleFor(x => x.LegacyTaxCode)
            .MaximumLength(14).WithMessage("Không được vượt quá {MaxLength} ký tự.")
            .Must(TaxCodeNormalizer.IsValidFormat)
            .WithMessage("MST cũ không đúng định dạng.")
            .When(x => !string.IsNullOrWhiteSpace(x.LegacyTaxCode));

        RuleFor(x => x.Settings)
            .NotNull().WithMessage("Thiếu cấu hình của công ty.");

        When(x => x.Settings is not null, () =>
        {
            RuleFor(x => x.Settings.RoundingTolerance)
                .InclusiveBetween(0m, 1000m)
                .WithMessage("Sai số làm tròn phải từ 0 đến 1000.");

            RuleFor(x => x.Settings.PriceSpikeThresholdPct)
                .GreaterThan(0m).WithMessage("Ngưỡng biến động giá phải lớn hơn 0%.")
                .LessThanOrEqualTo(1000m).WithMessage("Ngưỡng biến động giá không được vượt quá 1000%.");

            RuleFor(x => x.Settings.CertExpiryAlertDays)
                .NotEmpty().WithMessage("Vui lòng nhập ít nhất một mốc cảnh báo hết hạn chứng thư số.")
                .Must(days => days.All(d => d > 0 && d <= 365))
                .WithMessage("Mốc cảnh báo hết hạn chứng thư số phải từ 1 đến 365 ngày.");

            RuleFor(x => x.Settings.VatMethod)
                .Must(method => method is null || CompanySettings.TryParseVatMethod(method).HasValue)
                .WithMessage("Phương pháp tính thuế GTGT không hợp lệ.");
        });
    }
}

public sealed class CreateUserRequestValidator : AbstractValidator<CreateUserRequest>
{
    public CreateUserRequestValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Vui lòng nhập email.")
            .EmailAddress().WithMessage("Email không đúng định dạng.")
            .MaximumLength(255).WithMessage("Không được vượt quá {MaxLength} ký tự.");

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage("Vui lòng nhập mật khẩu.")
            .MinimumLength(8).WithMessage("Mật khẩu phải có ít nhất {MinLength} ký tự.")
            .MaximumLength(128).WithMessage("Không được vượt quá {MaxLength} ký tự.");

        RuleFor(x => x.FullName)
            .NotEmpty().WithMessage("Vui lòng nhập họ tên.")
            .MaximumLength(150).WithMessage("Không được vượt quá {MaxLength} ký tự.");

        RuleFor(x => x.Role)
            .IsInEnum().WithMessage("Vai trò người dùng không hợp lệ.");
    }
}

public sealed class DeleteUserRequestValidator : AbstractValidator<DeleteUserRequest>
{
    public DeleteUserRequestValidator()
    {
        RuleFor(x => x.Reason)
            .NotEmpty().WithMessage("Vui lòng nhập lý do xóa người dùng.")
            .MaximumLength(500).WithMessage("Không được vượt quá {MaxLength} ký tự.");
    }
}

public sealed class UpdateUserRequestValidator : AbstractValidator<UpdateUserRequest>
{
    public UpdateUserRequestValidator()
    {
        RuleFor(x => x.FullName)
            .NotEmpty().WithMessage("Vui lòng nhập họ tên.")
            .MaximumLength(150).WithMessage("Không được vượt quá {MaxLength} ký tự.")
            .When(x => x.FullName is not null);

        RuleFor(x => x.Role)
            .IsInEnum().WithMessage("Vai trò người dùng không hợp lệ.")
            .When(x => x.Role.HasValue);

        RuleFor(x => x.Password)
            .MinimumLength(8).WithMessage("Mật khẩu phải có ít nhất {MinLength} ký tự.")
            .MaximumLength(128).WithMessage("Không được vượt quá {MaxLength} ký tự.")
            .When(x => !string.IsNullOrEmpty(x.Password));
    }
}
