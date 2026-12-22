namespace EInvoiceAudit.Application.Features.VatEstimate;

public static class VatEstimateTexts
{
    public const string Disclaimer =
        "Bảng ước tính hỗ trợ rà soát, không thay thế tờ khai thuế GTGT chính thức. Số liệu chỉ tính trên các hóa đơn đang lưu trong hệ thống.";

    public const string DashboardNote =
        "Số liệu có thể khác Dashboard: Dashboard vẫn cộng hóa đơn chờ XML gốc (PENDING_XML) và chờ kiểm tra thủ công (MANUAL_REVIEW), còn bảng này để riêng các hóa đơn đó ở nhóm \"Chưa đánh giá được\" và không cộng vào số thuế.";

    public const string DirectMethod =
        "Công ty nộp thuế GTGT theo phương pháp trực tiếp nên không được khấu trừ thuế GTGT đầu vào. Bảng chỉ liệt kê hóa đơn để tham khảo, không tính số thuế phải nộp.";

    public static readonly IReadOnlyList<string> Limitations = new[]
    {
        "Chưa tính hóa đơn khai bổ sung ở kỳ khác.",
        "Chưa tính thuế GTGT khâu nhập khẩu.",
        "Chưa phân bổ thuế đầu vào dùng chung cho hoạt động chịu thuế và không chịu thuế.",
        "Chưa tính giảm thuế GTGT theo nghị quyết của Quốc hội.",
        "Chưa tách hàng hóa, dịch vụ dùng cho dự án đầu tư.",
        "Mua trả chậm, trả góp chưa đến hạn thanh toán có quy định riêng. Hóa đơn \"Đang treo\" nghĩa là cần kiểm tra chứng từ, không phải đã mất quyền khấu trừ.",
        "Hóa đơn đầu vào lập trước 01/07/2025 áp dụng quy định cũ nên được để ở nhóm \"Chưa đánh giá được\"."
    };
}
