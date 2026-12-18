# Vietnamese Root & Intermediate CA Trust Store (`certs/vn-ca`)

Thư mục này chứa các chứng thư số Root CA và Intermediate CA công khai của Việt Nam để hệ thống xác thực chuỗi chứng thư (`X509Chain` với `X509ChainTrustMode.CustomRootTrust`) khi kiểm tra chữ ký số XMLDSig trên hóa đơn điện tử.

## Định dạng được hỗ trợ

`FileSystemTrustedCaStore` đọc **đệ quy mọi thư mục con** và nhận các tệp dưới đây. Kho trong repo chỉ dùng `.cer` phẳng (xem mục Nội dung kho hiện tại).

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

Kho dùng cấu trúc **phẳng**: mỗi tệp `.cer` (PEM) ở thư mục gốc chứa đúng **một** chứng thư CA. Tên tệp viết thường, kebab-case, không dấu, không khoảng trắng. Các bundle `.p7b` gốc của nhà cung cấp đã được phân giải. Chứng thư Timestamping của FPT, VNPT và Viettel không phải CA nên không được giữ lại. Tổng cộng: 2 Root và 13 Intermediate.

| Tệp | Loại | Chứng thư | Cấp bởi | Hết hạn | SHA-256 (8 ký tự đầu) |
| --- | --- | --- | --- | --- | --- |
| `vn-root-ca.cer` | Root | Vietnam National Root CA | Tự ký | 2039-04-15 | `BAC8BF60` |
| `vn-root-ca-rs.cer` | Root | VIETNAM NATIONAL ROOT CA - RS | Tự ký | 2050-11-19 | `12AFEBA2` |
| `bkav-ca-rs.cer` | Intermediate | BkavCA RS | Vietnam National Root CA | 2027-07-07 | `28EB5572` |
| `bkav-ca-sha256.cer` | Intermediate | BkavCA SHA256 | Vietnam National Root CA | 2029-05-09 | `B30C57C8` |
| `fpt-ca-rs.cer` | Intermediate | FPT Certification Authority RS | Vietnam National Root CA | 2027-01-25 | `CB60732F` |
| `fpt-ca-sha256-2025.cer` | Intermediate | FPT Certification Authority SHA256 | Vietnam National Root CA | 2030-01-07 | `D36F1110` |
| `misa-ca-rs.cer` | Intermediate | MISA-CA RS (cũ) | Vietnam National Root CA | 2026-12-03 | `6F471D78` |
| `misa-ca-rs-2026.cer` | Intermediate | MISA-CA RS | VIETNAM NATIONAL ROOT CA - RS | 2031-05-28 | `626BC107` |
| `misa-ca-sha256-2024.cer` | Intermediate | MISA-CA SHA256 | Vietnam National Root CA | 2029-05-14 | `8D375013` |
| `vnpt-ca-sha2.cer` | Intermediate | VNPT-CA SHA2 | Vietnam National Root CA | 2029-08-30 | `7D6BA524` |
| `vnpt-smartca-rs.cer` | Intermediate | VNPT SmartCA RS | Vietnam National Root CA | 2026-11-18 | `95CF8F36` |
| `vnpt-smartca-rs-2026.cer` | Intermediate | VNPT SmartCA RS 2026 | VIETNAM NATIONAL ROOT CA - RS | 2031-04-28 | `6987DCEA` |
| `viettel-ca-rs.cer` | Intermediate | Viettel-CA RS | Vietnam National Root CA | 2027-09-26 | `860BCBE2` |
| `viettel-ca-rs-2026.cer` | Intermediate | Viettel-CA RS 2026 | VIETNAM NATIONAL ROOT CA - RS | 2031-03-29 | `2D729CB2` |
| `viettel-ca-sha2-2024.cer` | Intermediate | Viettel-CA SHA2 | Vietnam National Root CA | 2029-04-17 | `DCC79CAC` |

Các CA trung gian đã hết hạn vẫn được giữ, vì chuỗi được kiểm tra tại thời điểm ký của hóa đơn cũ.

## Cách thêm chứng thư CA

1. Tải chứng thư công khai từ **NEAC** (`rootca.gov.vn`) hoặc trang của nhà cung cấp CA (MISA-CA, VNPT-CA, Viettel-CA, BKAV-CA, FPT-CA, NewTel-CA, FastCA, Safe-CA, EasyCA, ...).
2. Nếu nhà cung cấp phát hành bundle `.p7b`, hãy tách thành từng tệp `.cer`, chỉ giữ chứng thư có BasicConstraints `CA=true`. Đối chiếu thumbprint SHA-256 với bảng trên để bỏ chứng thư trùng. Đặt tệp vào thư mục gốc này, đặt tên kebab-case không dấu theo dạng `<nha-cung-cap>-ca-<dong>-<nam>.cer`, rồi bổ sung một dòng vào bảng.
   - Loader vẫn đọc được `.crt`, `.der`, `.p7b`, `.p7c` và thư mục con, nhưng kho trong repo giữ cấu trúc phẳng để dễ rà soát.
   - **Lưu ý bảo mật:** chỉ đặt chứng thư công khai. **Không bao giờ** đặt khóa bí mật (`.key`, `.pfx`, `.p12`) vào đây.
3. Khởi động lại backend và kiểm tra log `Loaded N root and M intermediate VN CA certificates`.
4. Khi chạy qua Docker Compose, thư mục này được mount chỉ đọc (`ro`) vào `/app/certs/vn-ca` theo biến môi trường `VN_CA_CERTS_PATH`.

## Cơ chế dự phòng (Offline / Thiếu chứng thư CA)

- Nếu thư mục này chưa có chứng thư CA hoặc máy chủ không thể kết nối tới OCSP/CRL của nhà cung cấp CA:
  - Bước kiểm tra toàn vẹn toán học chữ ký (`SignedXml.CheckSignature`) vẫn chạy độc lập và chính xác.
  - Bước kiểm tra chuỗi tin cậy (`CA_CHAIN`) sẽ ghi nhận trạng thái `WARNING` (`CA_UNVERIFIED_OFFLINE`) thay vì báo lỗi `FAIL` sai lệch.
- Nếu kho đã có Root nhưng thiếu CA cấp chứng thư cho người bán, kết quả là `WARNING` (`CA_UNKNOWN_ISSUER`) kèm tên đơn vị cấp. Chỉ bổ sung CA vào kho sau khi xác nhận đó là tổ chức được cấp phép, rồi chạy lại hậu kiểm. Nếu tên đơn vị cấp trùng một CA trong kho nhưng thông tin định danh khác, cảnh báo nêu rõ dấu hiệu mạo danh.
- Ngoại lệ là các trường hợp giả mạo, luôn trả về `FAIL` dù kho thiếu chứng thư hay mất mạng:
  - `CA_UNTRUSTED_ROOT`: chuỗi kết thúc ở một chứng thư tự ký không có trong kho (chứng thư tự cấp, hoặc Root lạ nhúng trong `<X509Data>`).
  - `CA_ISSUER_MISMATCH`: chứng thư ghi đơn vị cấp (hoặc tên Root tự ký) trùng tên một CA trong kho nhưng không được khóa của CA đó ký. Tên được so sánh không phân biệt hoa/thường, khoảng trắng, thứ tự RDN và kiểu mã hóa chuỗi.
  - Vì vậy, khi một nhà cung cấp CA đổi khóa nhưng giữ nguyên tên, cần bổ sung chứng thư CA mới vào kho; nếu không, hóa đơn ký bằng khóa mới sẽ bị coi là mạo danh.
