using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Features.Reports;

public interface IReportService
{
    Task<ReportSummaryResponse> GetSummaryAsync(ReportSummaryQuery query, CancellationToken cancellationToken = default);

}
