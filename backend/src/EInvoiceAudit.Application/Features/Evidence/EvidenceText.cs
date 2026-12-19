using EInvoiceAudit.Domain.Entities;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Features.Evidence;

public static class EvidenceText
{
    public static readonly IReadOnlyDictionary<string, string> ReasonsByCode = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["SELLER_SIGNATURE_MISSING"] = "Không tìm thấy chữ ký số của người bán trong tệp XML.",
        ["SIGNATURE_MISSING_INVOICE_REFERENCE"] = "Vùng ký của chữ ký số không bảo vệ nội dung hóa đơn, nghi ngờ giả mạo cấu trúc XML.",
        ["SIGNATURE_MULTIPLE_INVOICE_DATA"] = "Tệp XML có nhiều phần dữ liệu hóa đơn nhưng chữ ký số chỉ bảo vệ một phần.",
        ["SIGNER_CERTIFICATE_MISSING"] = "Không tìm thấy chứng thư số đi kèm trong chữ ký của người bán.",
        ["SIGNATURE_INVALID"] = "Chữ ký số người bán không hợp lệ: nội dung hóa đơn hoặc thời điểm ký đã bị sửa sau khi ký.",
        ["SIGNATURE_MALFORMED"] = "Cấu trúc chữ ký số trong tệp XML bị lỗi hoặc không đúng chuẩn.",
        ["CQT_SIGNATURE_INVALID"] = "Chữ ký số của cơ quan thuế không hợp lệ.",
        ["CQT_CERT_SELF_SIGNED"] = "Chữ ký ghi là của cơ quan thuế được tạo bằng chứng thư tự ký, có dấu hiệu giả mạo.",
        ["CQT_CERT_UNTRUSTED"] = "Chứng thư của chữ ký cơ quan thuế không thuộc kho tin cậy.",
        ["CQT_ISSUER_MISMATCH"] = "Chứng thư của chữ ký cơ quan thuế mạo danh đơn vị cấp.",
        ["CQT_CERT_REVOKED"] = "Chứng thư của chữ ký cơ quan thuế đã bị thu hồi.",
        ["CQT_IDENTITY_MISMATCH"] = "Chứng thư của chữ ký cơ quan thuế không cấp cho cơ quan thuế.",
        ["CQT_TRUST_ANCHOR_MISSING"] = "Chữ ký cơ quan thuế toàn vẹn nhưng chưa xác minh được nguồn gốc vì kho tin cậy chưa có CA gốc tương ứng.",
        ["CQT_CODE_MISSING_FOR_CASH_REGISTER"] = "Hóa đơn máy tính tiền thiếu mã của cơ quan thuế.",
        ["CQT_SIGNATURE_MISSING_FOR_CODED_INVOICE"] = "Hóa đơn có mã bị thiếu chữ ký số hoặc mã của cơ quan thuế.",
        ["MST_12_TO_10_MAPPING_FAILED"] = "Mã số thuế và tên người bán không khớp với chứng thư số.",
        ["SIGNER_TAX_CODE_MISMATCH"] = "Chứng thư số thuộc về đơn vị có mã số thuế khác người bán.",
        ["SIGNER_TAX_CODE_NOT_IN_CERTIFICATE"] = "Chứng thư số không ghi mã số thuế và tên chủ thể không khớp người bán.",
        ["SIGNING_TIME_MISSING"] = "Không có thông tin thời điểm ký số.",
        ["SIGNING_TIME_NOT_SIGNED"] = "Thời điểm ký nằm ngoài vùng được chữ ký số bảo vệ nên không được dùng.",
        ["SIGNING_TIME_AMBIGUOUS"] = "Chữ ký số chứa nhiều thời điểm ký mâu thuẫn nhau.",
        ["SIGNING_TIME_UNPARSEABLE"] = "Thời điểm ký số không đúng định dạng ngày giờ.",
        ["SIGNING_TIME_OUTSIDE_CERT_VALIDITY"] = "Hóa đơn được ký ngoài thời hạn hiệu lực của chứng thư số.",
        ["SIGNED_BEFORE_ISSUE_DATE"] = "Hóa đơn được ký trước ngày lập hóa đơn.",
        ["SIGNING_DELAYED"] = "Hóa đơn được ký chậm so với ngày lập hóa đơn.",
        ["CA_CERT_REVOKED"] = "Chứng thư số của người bán hoặc của CA trung gian đã bị thu hồi trước hoặc tại thời điểm ký.",
        ["CA_CERT_REVOKED_AFTER_SIGNING"] = "Chứng thư được tin cậy tại thời điểm ký nhưng đã bị thu hồi sau đó. Cần kiểm tra thủ công.",
        ["CA_REVOCATION_EVIDENCE_EXPIRED"] = "Chuỗi chứng thư được tin cậy tại thời điểm ký, nhưng một chứng thư nay đã hết hạn và nơi cấp không còn công bố dữ liệu thu hồi đủ để chứng minh trạng thái lúc ký.",
        ["CA_REVOCATION_UNKNOWN"] = "Chuỗi chứng thư được tin cậy nhưng chưa xác minh được chứng thư có bị thu hồi hay không.",
        ["CA_REVOCATION_NOT_CHECKED"] = "Chuỗi chứng thư được tin cậy nhưng hệ thống đang tắt kiểm tra thu hồi chứng thư.",
        ["CA_ISSUER_MISMATCH"] = "Chứng thư ghi tên một CA được tin cậy nhưng không được khóa của CA đó ký, có dấu hiệu giả mạo.",
        ["CA_UNTRUSTED_ROOT"] = "Chuỗi chứng thư kết thúc tại chứng thư tự ký không thuộc danh sách CA gốc được tin cậy.",
        ["CA_CHAIN_INVALID"] = "Chuỗi chứng thư số không hợp lệ tại thời điểm ký.",
        ["CA_UNKNOWN_ISSUER"] = "Nơi cấp chứng thư không có trong kho CA tin cậy nên chưa xác minh được người ký.",
        ["CA_UNVERIFIED_OFFLINE"] = "Chưa xác thực được đầy đủ chuỗi chứng thư số.",
        ["MATH_DISCREPANCY"] = "Có sai lệch về thành tiền, thuế GTGT hoặc tổng tiền thanh toán.",
        ["EXCHANGE_RATE_MISSING"] = "Hóa đơn ngoại tệ thiếu tỷ giá hợp lệ nên chưa quy đổi được sang VND.",
        ["TOTAL_AMOUNT_MISSING"] = "Hóa đơn thiếu tổng tiền thanh toán.",
        ["BUYER_TAX_CODE_MISSING"] = "Hóa đơn đầu vào chưa có mã số thuế người mua.",
        ["BUYER_TAX_CODE_MISMATCH"] = "Mã số thuế người mua không khớp với doanh nghiệp.",
        ["SELLER_TAX_CODE_MISSING"] = "Hóa đơn thiếu mã số thuế người bán.",
        ["SELLER_TAX_CODE_MISMATCH"] = "Mã số thuế người bán không khớp với doanh nghiệp.",
        ["INVALID_TAX_CODE_FORMAT"] = "Mã số thuế người bán không đúng định dạng.",
        ["VIETQR_UNAVAILABLE"] = "Chưa tra cứu được mã số thuế vì dịch vụ bên ngoài không phản hồi.",
        ["TAX_CODE_NOT_FOUND"] = "Không tìm thấy mã số thuế người bán trong danh bạ tra cứu.",
        ["SELLER_NAME_MISMATCH"] = "Tên người bán trên hóa đơn khác tên đăng ký theo mã số thuế.",
        ["PDF_SCANNED_MANUAL_REVIEW"] = "Tệp PDF là bản quét hoặc thiếu thông tin nhận diện nên không đọc tự động được.",
        ["PDF_XML_TAMPER_MISMATCH"] = "Nội dung PDF không khớp tệp XML gốc, nghi ngờ PDF đã bị sửa.",
        ["PDF_CONTENT_MISMATCH"] = "Người mua hoặc hàng hóa trên PDF khác tệp XML gốc.",
        ["PDF_MCCQT_MISMATCH"] = "Mã của cơ quan thuế trên PDF khác tệp XML gốc.",
        ["PDF_PARTIAL_EXTRACTION"] = "Không đọc được đầy đủ các trường trên PDF. Các trường đọc được đều khớp tệp XML gốc."
    };

    private static readonly IReadOnlyDictionary<AuditCheckCode, string> PassReasons = new Dictionary<AuditCheckCode, string>
    {
        [AuditCheckCode.SIGNATURE] = "Chữ ký số người bán hợp lệ, nội dung hóa đơn không bị sửa sau khi ký.",
        [AuditCheckCode.SIGNING_TIME] = "Thời điểm ký nằm trong thời hạn của chứng thư số và phù hợp ngày lập.",
        [AuditCheckCode.CA_CHAIN] = "Chuỗi chứng thư được tin cậy tại thời điểm ký và chưa bị thu hồi.",
        [AuditCheckCode.MATH] = "Thành tiền, thuế GTGT và tổng tiền thanh toán khớp nhau.",
        [AuditCheckCode.TAX_CODE] = "Mã số thuế tra cứu được và tên người bán khớp.",
        [AuditCheckCode.PDF_CROSSCHECK] = "Các trường đối chiếu trên PDF khớp tệp XML gốc."
    };

    public static string CheckName(AuditCheckCode code) => code switch
    {
        AuditCheckCode.SIGNATURE => "Chữ ký số người bán",
        AuditCheckCode.SIGNING_TIME => "Thời điểm ký số",
        AuditCheckCode.CA_CHAIN => "Hiệu lực chứng thư số",
        AuditCheckCode.MATH => "Công thức và thuế GTGT",
        AuditCheckCode.TAX_CODE => "Tra cứu MST người bán",
        AuditCheckCode.PDF_CROSSCHECK => "Đối chiếu PDF với XML",
        _ => code.ToString()
    };

    public static string CheckStatus(AuditCheckStatus status) => status switch
    {
        AuditCheckStatus.PASS => "Đạt",
        AuditCheckStatus.WARNING => "Cần lưu ý",
        AuditCheckStatus.FAIL => "Không đạt",
        _ => "Chưa tra cứu được"
    };

    public static string AuditStatusName(AuditStatus status) => status switch
    {
        AuditStatus.VERIFIED => "Đã xác thực",
        AuditStatus.WARNING => "Có cảnh báo",
        AuditStatus.INVALID => "Không hợp lệ",
        AuditStatus.PENDING_XML => "Chờ tệp XML",
        _ => "Cần kiểm tra thủ công"
    };

    public static string LifecycleName(LifecycleStatus status) => status switch
    {
        LifecycleStatus.ORIGINAL => "Hóa đơn gốc",
        LifecycleStatus.REPLACED => "Đã bị thay thế",
        LifecycleStatus.ADJUSTED => "Đã điều chỉnh",
        _ => "Đã hủy"
    };

    public static string Reason(AuditCheck check, IReadOnlyDictionary<string, string> details)
    {
        if (details.TryGetValue("errorCode", out var code) && code.Length > 0)
        {
            return ReasonsByCode.TryGetValue(code, out var reason) ? $"{reason} Mã: {code}." : $"{check.Message} Mã: {code}.";
        }

        return check.Status == AuditCheckStatus.PASS && PassReasons.TryGetValue(check.CheckCode, out var passed)
            ? passed
            : check.Message;
    }
}
