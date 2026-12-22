using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Features.Reports;

public static class ReportExportTexts
{
    public const string NoLinesItemName = "Chưa có dòng hàng";
    public const string ResidualNature = "Chênh lệch";
    public const string ResidualItemName = "Chênh lệch so với tổng hóa đơn";
    public const string NotApplicable = "Không áp dụng";

    public static string Direction(InvoiceDirection direction) =>
        direction == InvoiceDirection.INPUT ? "Đầu vào" : "Đầu ra";

    public static string AuditStatus(AuditStatus status) => status switch
    {
        Domain.Enums.AuditStatus.VERIFIED => "Đã xác thực",
        Domain.Enums.AuditStatus.WARNING => "Cảnh báo",
        Domain.Enums.AuditStatus.INVALID => "Không hợp lệ",
        Domain.Enums.AuditStatus.PENDING_XML => "Chờ XML gốc",
        Domain.Enums.AuditStatus.MANUAL_REVIEW => "Cần nhập thủ công",
        _ => status.ToString()
    };

    public static string PaymentConfirmation(InvoiceDirection direction, PaymentConfirmationStatus status) =>
        direction == InvoiceDirection.OUTPUT
            ? NotApplicable
            : status switch
            {
                PaymentConfirmationStatus.CONFIRMED_NON_CASH => "Đã có chứng từ không dùng tiền mặt",
                PaymentConfirmationStatus.CONFIRMED_CASH => "Đã thanh toán bằng tiền mặt",
                _ => "Chưa xác nhận"
            };

    public static string Nature(int? nature) => nature switch
    {
        InvoiceLineNature.Goods => "Hàng hóa, dịch vụ",
        InvoiceLineNature.Promotion => "Khuyến mại",
        InvoiceLineNature.Discount => "Chiết khấu thương mại",
        InvoiceLineNature.Note => "Ghi chú, diễn giải",
        null => "Không rõ",
        _ => $"Khác ({nature})"
    };

    public static string? AuditNote(AuditStatus status) => status switch
    {
        Domain.Enums.AuditStatus.WARNING => "Hậu kiểm có cảnh báo, cần rà soát",
        Domain.Enums.AuditStatus.PENDING_XML => "Chờ XML gốc, cần rà soát",
        Domain.Enums.AuditStatus.MANUAL_REVIEW => "Cần nhập thủ công, cần rà soát",
        _ => null
    };

    public static string? Issue(VatRateAllocationIssue issue) => issue switch
    {
        VatRateAllocationIssue.NOT_CONVERTED => "Thiếu tỷ giá - chưa quy đổi VND, không cộng vào tổng",
        VatRateAllocationIssue.NO_LINES => "Chưa có dòng hàng từ XML, chưa phân loại được thuế suất",
        VatRateAllocationIssue.XML_UNREADABLE => "Không đọc được XML gốc để xác định tính chất dòng hàng",
        VatRateAllocationIssue.UNRATED_LINE => "Có dòng hàng không ghi thuế suất",
        VatRateAllocationIssue.TOTALS_MISMATCH => "Tổng theo thuế suất lệch tổng hóa đơn, phần chênh lệch để ở nhóm chưa phân loại",
        _ => null
    };

    public static string LineNote(InvoiceLineSource source, ExportInvoiceLine line, bool converted)
    {
        var notes = new List<string>();
        if (source == InvoiceLineSource.UNREADABLE)
        {
            notes.Add(Issue(VatRateAllocationIssue.XML_UNREADABLE)!);
        }

        if (line.IsNote)
        {
            notes.Add("Dòng ghi chú, không tính tiền");
        }
        else if (!converted)
        {
            notes.Add(Issue(VatRateAllocationIssue.NOT_CONVERTED)!);
        }

        return string.Join("; ", notes);
    }

    public const string NoLinesNote = "Chưa có dòng hàng từ XML; số tiền VND lấy từ tổng hóa đơn";
    public const string ResidualNote = "Làm tròn quy đổi, chiết khấu cấp hóa đơn hoặc dòng hàng lệch tổng; dòng này giúp tổng khớp tổng hóa đơn";
}
