using System.Text.RegularExpressions;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Domain.Entities;
using FluentValidation;

namespace EInvoiceAudit.Application.Validators;

public sealed partial class ImapConnectionFieldsValidator : AbstractValidator<IImapConnectionFields>
{
    public ImapConnectionFieldsValidator()
    {
        RuleFor(x => x.Host)
            .Must(IsHostName).WithMessage("Máy chủ IMAP phải là tên miền hoặc địa chỉ IP hợp lệ, ví dụ imap.gmail.com.");

        RuleFor(x => x.Port)
            .NotNull().WithMessage("Vui lòng nhập cổng IMAP.")
            .InclusiveBetween(1, 65535).WithMessage("Cổng IMAP phải từ 1 đến 65535.");

        RuleFor(x => x.Username)
            .Must(value => !string.IsNullOrWhiteSpace(value)).WithMessage("Vui lòng nhập tên đăng nhập hộp thư.")
            .MaximumLength(EmailSyncConfig.UsernameMaxLength).WithMessage("Tên đăng nhập không được vượt quá {MaxLength} ký tự.")
            .Must(HasNoControlCharacters).WithMessage("Tên đăng nhập chứa ký tự không hợp lệ.");

        RuleFor(x => x.Password)
            .MaximumLength(EmailSyncConfig.PasswordMaxLength).WithMessage("Mật khẩu không được vượt quá {MaxLength} ký tự.")
            .Must(HasNoControlCharacters).WithMessage("Mật khẩu chứa ký tự không hợp lệ.");

        RuleFor(x => x.Folder)
            .MaximumLength(EmailSyncConfig.FolderMaxLength).WithMessage("Tên thư mục không được vượt quá {MaxLength} ký tự.")
            .Must(HasNoControlCharacters).WithMessage("Tên thư mục chứa ký tự không hợp lệ.");
    }

    public static bool IsHostName(string? host) =>
        !string.IsNullOrWhiteSpace(host) && HostPattern().IsMatch(host.Trim());

    private static bool HasNoControlCharacters(string? value) =>
        value is null || !value.Any(char.IsControl);

    [GeneratedRegex(@"^(?=.{1,253}$)(?:(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)*[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?|[0-9A-Fa-f:.]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex HostPattern();
}

public sealed class UpdateEmailSyncConfigRequestValidator : AbstractValidator<UpdateEmailSyncConfigRequest>
{
    public UpdateEmailSyncConfigRequestValidator()
    {
        Include(new ImapConnectionFieldsValidator());

        RuleFor(x => x.SyncFromDate)
            .NotNull().WithMessage("Vui lòng chọn ngày bắt đầu lấy thư.")
            .Must(date => date is null || date.Value <= DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)))
            .WithMessage("Ngày bắt đầu lấy thư không được ở tương lai.");

        RuleFor(x => x.IntervalMinutes)
            .NotNull().WithMessage("Vui lòng nhập chu kỳ đồng bộ.")
            .InclusiveBetween(EmailSyncConfig.MinIntervalMinutes, EmailSyncConfig.MaxIntervalMinutes)
            .WithMessage($"Chu kỳ đồng bộ phải từ {EmailSyncConfig.MinIntervalMinutes} đến {EmailSyncConfig.MaxIntervalMinutes} phút.");
    }
}

public sealed class TestEmailSyncConnectionRequestValidator : AbstractValidator<TestEmailSyncConnectionRequest>
{
    public TestEmailSyncConnectionRequestValidator()
    {
        Include(new ImapConnectionFieldsValidator());
    }
}
