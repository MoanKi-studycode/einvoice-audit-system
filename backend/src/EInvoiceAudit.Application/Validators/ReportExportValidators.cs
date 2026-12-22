using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Reports;
using FluentValidation;

namespace EInvoiceAudit.Application.Validators;

public sealed class ReportExportQueryValidator : AbstractValidator<ReportExportQuery>
{
    public ReportExportQueryValidator()
    {
        RuleFor(x => x.Format)
            .Must(format => ReportExportFormats.TryParse(format, out _))
            .WithMessage("Định dạng bảng kê phải là STANDARD, VAT_RATE_SUMMARY hoặc LINE_ITEMS.");
    }
}
