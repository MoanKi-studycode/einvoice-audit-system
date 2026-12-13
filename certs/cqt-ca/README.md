# Kho tin cậy chữ ký Cơ quan Thuế (`certs/cqt-ca`)

Thư mục này chỉ chứa chứng thư **Root CA / Intermediate CA của Nhà nước** (hệ thống chứng thực chữ ký số chuyên dùng Chính phủ do Ban Cơ yếu Chính phủ vận hành, thường gọi là VGCA). Đây là các CA cấp chứng thư cho Tổng cục Thuế / Cục Thuế để ký `<DSCKS><CQT><Signature>` và cấp `<MCCQT>` trên hóa đơn có mã.

Thư mục được gắn vào container tại `/app/certs/cqt-ca` (biến `CQT_CA_CERTS_PATH`). Đây là kho **tách riêng** với `certs/vn-ca`:
- `certs/vn-ca` chứa CA thương mại (MISA-CA, VNPT-CA, Viettel-CA...) cấp cho **người bán**, dùng cho kiểm tra `CA_CHAIN`.
- `certs/cqt-ca` chỉ dùng để xác thực chữ ký của **Cơ quan Thuế**.

**Không** chép CA thương mại vào đây. Nếu chép vào, bất kỳ ai mua được chứng thư thương mại đặt tên "Tổng cục Thuế" cũng có thể làm giả chữ ký CQT.

## Định dạng

Giống `certs/vn-ca`: hệ thống đọc đệ quy các tệp `.cer`, `.crt`, `.der`, `.p7b`, `.p7c` (DER hoặc PEM). Chứng thư tự ký có `CA=true` được nạp làm Root; chứng thư CA không tự ký được nạp làm Intermediate. Log khởi động ghi số chứng thư đã nạp vào kho `CQT CA`.

## Cách nạp Root VGCA

1. Tải chứng thư Root CA và CA trung gian cấp cho cơ quan thuế từ trang chính thức của Ban Cơ yếu Chính phủ (ca.gov.vn).
2. Đối chiếu dấu vân tay (thumbprint SHA-256) với giá trị công bố chính thức, rồi chép tệp `.cer`/`.crt` vào thư mục này.
3. Khởi động lại backend (`docker compose restart backend`).

## Hệ quả khi kiểm tra chữ ký `SIGNATURE`

| Tình huống chữ ký `<CQT>` | Kết quả | Mã lỗi |
| --- | --- | --- |
| Chuỗi tới Root trong kho này **và** CN/O của chứng thư chứa một tên trong `CQT_SIGNER_NAMES` (mặc định `Tổng cục Thuế;Cục Thuế`, không phân biệt dấu) | `PASS` | `CQT_CERT_TRUSTED` |
| Chứng thư CQT tự ký (ví dụ khóa tự tạo đặt tên "Tổng cục Thuế") | `FAIL` | `CQT_CERT_SELF_SIGNED` |
| Chuỗi kết thúc ở Root tự ký không có trong kho này (kể cả khi kho còn rỗng) | `FAIL` | `CQT_CERT_UNTRUSTED` |
| Mạo danh tên một CA có trong kho nhưng không được khóa CA đó ký | `FAIL` | `CQT_ISSUER_MISMATCH` |
| Chứng thư bị thu hồi | `FAIL` | `CQT_CERT_REVOKED` |
| Chuỗi tin cậy nhưng không cấp cho Cơ quan Thuế | `FAIL` | `CQT_IDENTITY_MISMATCH` |
| Kho chưa có Root, hoặc CA cấp chưa nối tới Root nào trong kho | `WARNING` | `CQT_TRUST_ANCHOR_MISSING` |

Khi kho còn rỗng, mọi hóa đơn có chữ ký CQT đều dừng ở mức `WARNING`, **không bao giờ** `PASS`. Kế toán cần tra cứu hóa đơn trên Cổng hóa đơn điện tử để đối chiếu mã CQT cho tới khi quản trị viên nạp Root VGCA.
