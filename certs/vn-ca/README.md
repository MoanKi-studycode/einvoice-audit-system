# Vietnamese Root & Intermediate CA Trust Store (`certs/vn-ca`)

Thư mục này chứa các chứng thư số Root CA và Intermediate CA công khai của Việt Nam để hệ thống xác thực chuỗi chứng thư (`X509Chain` với `X509ChainTrustMode.CustomRootTrust`) khi kiểm tra chữ ký số XMLDSig trên hóa đơn điện tử.

## Định dạng được hỗ trợ

`FileSystemTrustedCaStore` đọc **đệ quy mọi thư mục con** và nhận các tệp:

| Đuôi tệp | Nội dung |
| --- | --- |
| `.cer`, `.crt`, `.der` | Một chứng thư DER, hoặc một/nhiều khối PEM `-----BEGIN CERTIFICATE-----` |
| `.p7b`, `.p7c` | Bundle PKCS#7 dạng DER hoặc PEM `-----BEGIN PKCS7-----` (thường gồm CA trung gian + Root) |
| `.pem` | Như `.cer`; lưu ý `certs/**/*.pem` bị `.gitignore` nên không dùng cho tệp cần commit |

Quy tắc khi nạp:
- Khử trùng lặp theo SHA-256 thumbprint (Root quốc gia lặp lại trong hầu hết bundle).
- Root = tự ký **và** có BasicConstraints `CA=true`; Intermediate = không tự ký và có `CA=true`.
- Chứng thư không phải CA (ví dụ chứng thư Timestamping trong bundle của nhà cung cấp) bị bỏ qua; tệp không đọc được bị bỏ qua kèm cảnh báo.
- Log khởi động ghi số Root/Intermediate/trùng lặp/bỏ qua theo từng tệp và danh sách Intermediate đã nạp.

## Nội dung kho hiện tại

Bundle gốc của nhà cung cấp nằm trong `certificate-ca/` (giữ nguyên tệp phát hành để đối chiếu); các tệp `.cer` ở thư mục gốc là bản PEM trước đây và trùng với chứng thư trong bundle.

| Loại | Chứng thư | Cấp bởi | Hết hạn |
| --- | --- | --- | --- |
| Root | Vietnam National Root CA | Tự ký | 2039-04-15 |
| Root | VIETNAM NATIONAL ROOT CA - RS | Tự ký | 2050-11-19 |
| Intermediate | BkavCA RS | Vietnam National Root CA | 2027-07-07 |
| Intermediate | BkavCA SHA256 | Vietnam National Root CA | 2029-05-09 |
| Intermediate | FPT Certification Authority RS | Vietnam National Root CA | 2027-01-25 |
| Intermediate | FPT Certification Authority SHA256 | Vietnam National Root CA | 2030-01-07 |
| Intermediate | MISA-CA RS (cũ) | Vietnam National Root CA | 2026-12-03 |
| Intermediate | MISA-CA RS | VIETNAM NATIONAL ROOT CA - RS | 2031-05-28 |
| Intermediate | MISA-CA SHA256 | Vietnam National Root CA | 2029-05-14 |
| Intermediate | VNPT-CA SHA2 | Vietnam National Root CA | 2029-08-30 |
| Intermediate | VNPT SmartCA RS | Vietnam National Root CA | 2026-11-18 |
| Intermediate | VNPT SmartCA RS 2026 | VIETNAM NATIONAL ROOT CA - RS | 2031-04-28 |
| Intermediate | Viettel-CA RS | Vietnam National Root CA | 2027-09-26 |
| Intermediate | Viettel-CA RS 2026 | VIETNAM NATIONAL ROOT CA - RS | 2031-03-29 |
| Intermediate | Viettel-CA SHA2 | Vietnam National Root CA | 2029-04-17 |

Các CA trung gian đã hết hạn vẫn được giữ vì chuỗi được kiểm tra tại thời điểm ký của hóa đơn cũ. Ba bundle `*Timestamping*` chứa chứng thư Timestamping (không phải CA) nên chỉ đóng góp Root trùng lặp.

## Cách thêm chứng thư CA

1. Tải chứng thư công khai từ **NEAC** (`rootca.gov.vn`) hoặc trang của nhà cung cấp CA (MISA-CA, VNPT-CA, Viettel-CA, BKAV-CA, FPT-CA, NewTel-CA, FastCA, Safe-CA, EasyCA, ...).
2. Đặt tệp `.cer` / `.crt` / `.p7b` vào thư mục này hoặc một thư mục con (ví dụ `certificate-ca/`).
   - **Lưu ý bảo mật:** chỉ đặt chứng thư công khai. **Không bao giờ** đặt khóa bí mật (`.key`, `.pfx`, `.p12`) vào đây.
3. Khởi động lại backend và kiểm tra log `Loaded N root and M intermediate VN CA certificates`.
4. Khi chạy qua Docker Compose, thư mục này được mount chỉ đọc (`ro`) vào `/app/certs/vn-ca` theo biến môi trường `VN_CA_CERTS_PATH`.

## Cơ chế dự phòng (Offline / Thiếu chứng thư CA)

- Nếu thư mục này chưa có chứng thư CA hoặc máy chủ không thể kết nối tới OCSP/CRL của nhà cung cấp CA:
  - Bước kiểm tra toàn vẹn toán học chữ ký (`SignedXml.CheckSignature`) vẫn chạy độc lập và chính xác.
  - Bước kiểm tra chuỗi tin cậy (`CA_CHAIN`) sẽ ghi nhận trạng thái `WARNING` (`CA_UNVERIFIED_OFFLINE`) thay vì báo lỗi `FAIL` sai lệch.
- Ngoại lệ là các trường hợp giả mạo, luôn trả về `FAIL` dù kho thiếu chứng thư hay mất mạng:
  - `CA_UNTRUSTED_ROOT`: chuỗi kết thúc ở một chứng thư tự ký không có trong kho (chứng thư tự cấp, hoặc Root lạ nhúng trong `<X509Data>`).
  - `CA_ISSUER_MISMATCH`: chứng thư ghi đơn vị cấp (hoặc tên Root tự ký) trùng tên một CA trong kho nhưng không được khóa của CA đó ký. Tên được so sánh không phân biệt hoa/thường, khoảng trắng, thứ tự RDN và kiểu mã hóa chuỗi.
  - Vì vậy, khi một nhà cung cấp CA đổi khóa nhưng giữ nguyên tên, cần bổ sung chứng thư CA mới vào kho; nếu không, hóa đơn ký bằng khóa mới sẽ bị coi là mạo danh.
