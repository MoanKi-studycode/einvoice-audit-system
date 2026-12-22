using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;
using FluentValidation;

namespace EInvoiceAudit.Application.Validators;

public sealed class UpdatePaymentConfirmationsRequestValidator : AbstractValidator<UpdatePaymentConfirmationsRequest>
{
    public const int MaxInvoicesPerRequest = 200;

    public UpdatePaymentConfirmationsRequestValidator()
    {
        RuleFor(x => x.InvoiceIds)
            .NotEmpty().WithMessage("Vui lòng chọn ít nhất một hóa đơn.")
            .Must(ids => ids is null || ids.Count <= MaxInvoicesPerRequest)
            .WithMessage($"Mỗi lần chỉ xác nhận tối đa {MaxInvoicesPerRequest} hóa đơn.")
            .Must(ids => ids is null || ids.Distinct().Count() == ids.Count)
            .WithMessage("Danh sách hóa đơn bị trùng.")
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Mã hóa đơn không hợp lệ.");

        RuleFor(x => x.Status)
            .NotNull().WithMessage("Vui lòng chọn trạng thái chứng từ thanh toán.")
            .IsInEnum().WithMessage("Trạng thái chứng từ thanh toán không hợp lệ.");

        RuleFor(x => x.Reference)
            .MaximumLength(InvoicePaymentConfirmation.ReferenceMaxLength).WithMessage("Mã chứng từ không được vượt quá {MaxLength} ký tự.");

        RuleFor(x => x.Note)
            .MaximumLength(InvoicePaymentConfirmation.NoteMaxLength).WithMessage("Ghi chú không được vượt quá {MaxLength} ký tự.");

        When(x => x.Status == PaymentConfirmationStatus.CONFIRMED_NON_CASH, () =>
        {
            RuleFor(x => x.Reference)
                .Must(reference => !string.IsNullOrWhiteSpace(reference))
                .WithMessage("Vui lòng nhập mã chứng từ thanh toán không dùng tiền mặt.");

            RuleFor(x => x.PaymentDate)
                .NotNull().WithMessage("Vui lòng nhập ngày thanh toán.");
        });
    }
}
