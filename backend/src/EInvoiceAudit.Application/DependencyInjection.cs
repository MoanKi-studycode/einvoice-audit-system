using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Application.Features.Admin;
using EInvoiceAudit.Application.Features.Auth;
using EInvoiceAudit.Application.Features.EmailSync;
using EInvoiceAudit.Application.Features.Evidence;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Application.Features.PaymentConfirmations;
using EInvoiceAudit.Application.Features.Reconciliation;
using EInvoiceAudit.Application.Features.Reports;
using EInvoiceAudit.Application.Features.TaxRisk;
using EInvoiceAudit.Application.Features.Upload;
using EInvoiceAudit.Application.Features.VatEstimate;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace EInvoiceAudit.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly);
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IInvoiceUploadService, InvoiceUploadService>();
        services.AddScoped<IInvoiceService, InvoiceService>();
        services.AddScoped<IPaymentConfirmationService, PaymentConfirmationService>();
        services.AddScoped<IEvidencePackService, EvidencePackService>();
        services.AddScoped<IReconciliationService, ReconciliationService>();
        services.AddScoped<IReportService, ReportService>();
        services.AddScoped<IReportExportService, ReportExportService>();
        services.AddScoped<InvoiceLineLoader>();
        services.AddScoped<IAdminService, AdminService>();
        services.AddScoped<IEmailSyncConfigService, EmailSyncConfigService>();
        services.AddScoped<IEmailSyncService, EmailSyncService>();
        services.AddSingleton<EmailSyncRunStarter>();
        services.AddSingleton<EmailSyncRunner>();
        services.AddScoped<CurrentUserOverride>();
        services.AddScoped<ITaxRiskScanner, TaxRiskScanner>();
        services.AddScoped<ITaxRiskRadarService, TaxRiskRadarService>();
        services.AddScoped<IVatEstimateService, VatEstimateService>();
        return services;
    }
}
