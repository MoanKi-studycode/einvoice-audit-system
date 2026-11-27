# Vietnamese Root & Intermediate CA Trust Store (`certs/vn-ca`)

Thư mục này chứa các chứng thư số Root CA và Intermediate CA công khai (`.cer` hoặc `.crt`) của Việt Nam để hệ thống xác thực chuỗi chứng thư (`X509Chain` với `X509ChainTrustMode.CustomRootTrust`) khi kiểm tra chữ ký số XMLDSig trên hóa đơn điện tử.

## Cách cài đặt chứng thư CA

1. Tải các chứng thư số công khai (`.cer` / `.crt`, định dạng DER hoặc PEM) từ:
   - **NEAC (National Root CA Việt Nam):** Trung tâm Chứng thực điện tử Quốc gia (`rootca.gov.vn`)
   - **Các nhà cung cấp CA phổ biến tại Việt Nam:** MISA-CA, VNPT-CA, Viettel-CA, BKAV-CA, FPT-CA, NewTel-CA, FastCA, Safe-CA, EasyCA, v.v.
2. Đặt trực tiếp các tệp `.cer` hoặc `.crt` vào thư mục này (`certs/vn-ca/`).
   - **Lưu ý bảo mật:** Chỉ đặt chứng thư công khai (`.cer` / `.crt`). **Không bao giờ** đặt khóa bí mật (`.key`, `.pfx`, `.p12`) vào đây.
3. Khi chạy qua Docker Compose, thư mục này được mount ở chế độ chỉ đọc (`ro`) vào `/app/certs/vn-ca` theo biến môi trường `VN_CA_CERTS_PATH`.

## Cơ chế dự phòng (Offline / Thiếu chứng thư CA)

- Nếu thư mục này chưa có chứng thư CA hoặc máy chủ không thể kết nối tới OCSP/CRL của nhà cung cấp CA:
  - Bước kiểm tra toàn vẹn toán học chữ ký (`SignedXml.CheckSignature`) vẫn chạy độc lập và chính xác.
  - Bước kiểm tra chuỗi tin cậy (`CA_CHAIN`) sẽ ghi nhận trạng thái `WARNING` (`CA_UNVERIFIED_OFFLINE`) thay vì báo lỗi `FAIL` sai lệch.
