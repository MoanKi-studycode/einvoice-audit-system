using EInvoiceAudit.Application.DTOs;
using FluentValidation;

namespace EInvoiceAudit.Application.Validators;

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Vui lòng nhập email.")
            .EmailAddress().WithMessage("Email không đúng định dạng.")
            .MaximumLength(255).WithMessage("Không được vượt quá {MaxLength} ký tự.");

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage("Vui lòng nhập mật khẩu.")
            .MaximumLength(200).WithMessage("Không được vượt quá {MaxLength} ký tự.");
    }
}
