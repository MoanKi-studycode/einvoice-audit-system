using EInvoiceAudit.Application.DTOs;

namespace EInvoiceAudit.Application.Common.Interfaces;

public interface IGdtExcelParser
{
    IReadOnlyList<GdtInvoiceRecord> Parse(Stream excelStream);
}

public interface IGdtZipXmlParser
{
    Task<IReadOnlyList<GdtInvoiceRecord>> ParseAsync(Stream zipStream, CancellationToken cancellationToken = default);
}

public interface IExcelReportGenerator
{
    byte[] GenerateInvoiceStatement(ExcelReportData data);

    byte[] GenerateVatRateSummary(VatRateSummaryReportData data);

    byte[] GenerateLineItems(LineItemsReportData data);
}
