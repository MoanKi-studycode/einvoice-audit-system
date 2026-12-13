# Kho tin cậy chữ ký Cơ quan Thuế (`certs/cqt-ca`)

Thư mục này chỉ chứa chứng thư **Root CA / Intermediate CA của Nhà nước** (hệ thống chứng thực chữ ký số chuyên dùng Chính phủ do Ban Cơ yếu Chính phủ vận hành, thường gọi là VGCA). Đây là các CA cấp chứng thư cho Tổng cục Thuế / Cục Thuế để ký `<DSCKS><CQT><Signature>` và cấp `<MCCQT>` trên hóa đơn có mã.

Thư mục được gắn vào container tại `/app/certs/cqt-ca` (biến `CQT_CA_CERTS_PATH`). Đây là kho **tách riêng** với `certs/vn-ca`:
- `certs/vn-ca` chứa CA thương mại (MISA-CA, VNPT-CA, Viettel-CA...) cấp cho **người bán**, dùng cho kiểm tra `CA_CHAIN`.
- `certs/cqt-ca` chỉ dùng để xác thực chữ ký của **Cơ quan Thuế**.

**Không** chép CA thương mại vào đây. Nếu chép vào, bất kỳ ai mua được chứng thư thương mại đặt tên "Tổng cục Thuế" cũng có thể làm giả chữ ký CQT.

## Định dạng

Giống `certs/vn-ca`: hệ thống đọc đệ quy các tệp `.cer`, `.crt`, `.der`, `.p7b`, `.p7c` (DER hoặc PEM). Chứng thư tự ký có `CA=true` được nạp làm Root; chứng thư CA không tự ký được nạp làm Intermediate. Log khởi động ghi số chứng thư đã nạp vào kho `CQT CA`.

## Nội dung kho hiện tại

Kho dùng cấu trúc **phẳng** như `certs/vn-ca`: mỗi tệp `.cer` (PEM, giữ nguyên bản tải về từ Ban Cơ yếu Chính phủ) chứa đúng **một** chứng thư CA. Tên tệp viết thường, kebab-case, không dấu, không khoảng trắng. Tổng cộng: 2 Root và 6 Intermediate. Cả 6 Intermediate đều dựng được chuỗi tới một Root trong kho.

| Tệp | Loại | Chứng thư | Cấp bởi | Hết hạn | SHA-256 (8 ký tự đầu) |
| --- | --- | --- | --- | --- | --- |
| `vgca-root-ca.cer` | Root | Co quan chung thuc so chuyen dung Chinh phu (RootCA) | Tự ký | 2030-03-05 | `F7BC8905` |
| `vgca-root-ca-g2.cer` | Root | RootCA chuyên dùng Chính phủ G2 | Tự ký | 2048-08-14 | `F04BA4B4` |
| `vgca-bo-tai-chinh-ca.cer` | Intermediate | Co quan chung thuc so Bo Tai chinh | Co quan chung thuc so chuyen dung Chinh phu (RootCA) | 2030-03-04 | `A262CFA4` |
| `vgca-chinh-phu-ca.cer` | Intermediate | Co quan chung thuc so Chinh phu | Co quan chung thuc so chuyen dung Chinh phu (RootCA) | 2030-03-04 | `75E969C0` |
| `vgca-dang-cong-san-ca.cer` | Intermediate | Co quan chung thuc so Dang Cong san | Co quan chung thuc so chuyen dung Chinh phu (RootCA) | 2030-02-26 | `6E218B3E` |
| `vgca-co-quan-nha-nuoc-ca-g2.cer` | Intermediate | CA phục vụ các cơ quan Nhà nước G2 | RootCA chuyên dùng Chính phủ G2 | 2048-08-14 | `D8CAB7A4` |
| `vgca-co-quan-dang-ca-g2.cer` | Intermediate | CA phục vụ các cơ quan Đảng G2 | RootCA chuyên dùng Chính phủ G2 | 2048-08-14 | `E4B402E3` |
| `vgca-dich-vu-phan-mem-ca-g2.cer` | Intermediate | CA phục vụ cho dịch vụ phần mềm G2 | RootCA chuyên dùng Chính phủ G2 | 2048-08-14 | `40F30728` |

Các CA trung gian VGCA cấp chứng thư cho nhiều cơ quan, không chỉ Cơ quan Thuế. Vì vậy, chuỗi tin cậy tới Root VGCA **chưa đủ** để chấp nhận chữ ký `<CQT>`. Chứng thư ký còn phải mang tên Cơ quan Thuế theo `CQT_SIGNER_NAMES`; nếu không, kết quả là `CQT_IDENTITY_MISMATCH`.

## Cách nạp hoặc cập nhật chứng thư VGCA

1. Tải chứng thư Root CA và CA trung gian từ trang chính thức của Ban Cơ yếu Chính phủ (ca.gov.vn).
2. Đối chiếu thumbprint SHA-256 với giá trị công bố chính thức.
3. Đặt tệp vào thư mục gốc này, mỗi tệp một chứng thư, đặt tên `vgca-<don-vi>-ca[-g2].cer` (kebab-case, không dấu), rồi bổ sung một dòng vào bảng trên.
4. Khởi động lại backend (`docker compose restart backend`) và kiểm tra log `Loaded N root and M intermediate CQT CA certificates`.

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

Nếu kho bị làm rỗng (ví dụ triển khai quên mount thư mục), mọi hóa đơn có chữ ký CQT đều dừng ở mức `WARNING`, **không bao giờ** `PASS`. Khi đó kế toán cần tra cứu hóa đơn trên Cổng hóa đơn điện tử để đối chiếu mã CQT.
