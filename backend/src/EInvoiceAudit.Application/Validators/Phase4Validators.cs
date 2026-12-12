using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Application.DTOs;
using FluentValidation;

namespace EInvoiceAudit.Application.Validators;

public sealed class ManualKeyRequestValidator : AbstractValidator<ManualKeyRequest>
{
    public ManualKeyRequestValidator()
    {
        RuleFor(x => x.SellerTaxCode)
            .NotEmpty().WithMessage("Seller tax code is required.")
            .MaximumLength(14)
            .Must(TaxCodeNormalizer.IsValidFormat)
            .WithMessage("Seller tax code must be a valid 10-digit, 10-3 branch, or 12-digit tax code.");

        RuleFor(x => x.TemplateCode)
            .NotEmpty().WithMessage("Template code is required.")
            .MaximumLength(10);

        RuleFor(x => x.SerialCode)
            .NotEmpty().WithMessage("Serial code is required.")
            .MaximumLength(20);

        RuleFor(x => x.InvoiceNumber)
            .NotEmpty().WithMessage("Invoice number is required.")
            .MaximumLength(20);

        RuleFor(x => x.TotalAmount)
            .GreaterThanOrEqualTo(0m).WithMessage("Total amount must be non-negative.");

        RuleFor(x => x.SellerName)
            .MaximumLength(255)
            .When(x => x.SellerName is not null);

        RuleFor(x => x.LookupCode)
            .MaximumLength(100)
            .When(x => x.LookupCode is not null);
    }
}

public sealed class SoftDeleteInvoiceRequestValidator : AbstractValidator<SoftDeleteInvoiceRequest>
{
    public SoftDeleteInvoiceRequestValidator()
    {
        RuleFor(x => x.Reason)
            .NotEmpty().WithMessage("A deletion reason is mandatory.")
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("A deletion reason is mandatory.")
            .MaximumLength(1000).WithMessage("Deletion reason must not exceed 1000 characters.");
    }
}

public sealed class ExportZipRequestValidator : AbstractValidator<ExportZipRequest>
{
    public ExportZipRequestValidator()
    {
        RuleFor(x => x.InvoiceIds)
            .NotNull().WithMessage("InvoiceIds list is required.")
            .NotEmpty().WithMessage("At least one invoice ID must be provided.")
            .Must(ids => ids is null || ids.Count <= 500)
            .WithMessage("At most 500 invoices can be exported in a single ZIP archive.");
    }
}

public sealed class UpdateCompanyRequestValidator : AbstractValidator<UpdateCompanyRequest>
{
    public UpdateCompanyRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Company name is required.")
            .MaximumLength(255);

        RuleFor(x => x.TaxCode)
            .NotEmpty().WithMessage("Company tax code is required.")
            .MaximumLength(14)
            .Must(TaxCodeNormalizer.IsValidFormat)
            .WithMessage("Company tax code must be a valid 10-digit, 10-3 branch, or 12-digit tax code.");

        RuleFor(x => x.LegacyTaxCode)
            .MaximumLength(14)
            .Must(TaxCodeNormalizer.IsValidFormat)
            .WithMessage("Legacy tax code must be a valid tax code.")
            .When(x => !string.IsNullOrWhiteSpace(x.LegacyTaxCode));

        RuleFor(x => x.Settings)
            .NotNull().WithMessage("Company settings are required.");

        When(x => x.Settings is not null, () =>
        {
            RuleFor(x => x.Settings.RoundingTolerance)
                .GreaterThanOrEqualTo(0m)
                .LessThanOrEqualTo(1000m);

            RuleFor(x => x.Settings.PriceSpikeThresholdPct)
                .GreaterThan(0m)
                .LessThanOrEqualTo(1000m);

            RuleFor(x => x.Settings.CertExpiryAlertDays)
                .NotEmpty().WithMessage("At least one certificate expiry alert threshold day is required.")
                .Must(days => days.All(d => d > 0 && d <= 365))
                .WithMessage("Certificate expiry alert days must be between 1 and 365.");
        });
    }
}

public sealed class CreateUserRequestValidator : AbstractValidator<CreateUserRequest>
{
    public CreateUserRequestValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email is required.")
            .EmailAddress().WithMessage("Email format is invalid.")
            .MaximumLength(255);

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage("Password is required.")
            .MinimumLength(8).WithMessage("Password must be at least 8 characters.")
            .MaximumLength(128);

        RuleFor(x => x.FullName)
            .NotEmpty().WithMessage("Full name is required.")
            .MaximumLength(150);

        RuleFor(x => x.Role)
            .IsInEnum().WithMessage("Invalid user role.");
    }
}

public sealed class DeleteUserRequestValidator : AbstractValidator<DeleteUserRequest>
{
    public DeleteUserRequestValidator()
    {
        RuleFor(x => x.Reason)
            .NotEmpty().WithMessage("A reason is required to delete a user.")
            .MaximumLength(500);
    }
}

public sealed class UpdateUserRequestValidator : AbstractValidator<UpdateUserRequest>
{
    public UpdateUserRequestValidator()
    {
        RuleFor(x => x.FullName)
            .NotEmpty()
            .MaximumLength(150)
            .When(x => x.FullName is not null);

        RuleFor(x => x.Role)
            .IsInEnum()
            .When(x => x.Role.HasValue);

        RuleFor(x => x.Password)
            .MinimumLength(8).WithMessage("Password must be at least 8 characters.")
            .MaximumLength(128)
            .When(x => !string.IsNullOrEmpty(x.Password));
    }
}
