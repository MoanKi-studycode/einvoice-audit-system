# CA nội bộ cho máy chủ mail doanh nghiệp

Chỉ cần thư mục này khi máy chủ IMAP của công ty dùng chứng thư do CA nội bộ cấp (không phải CA công cộng).

1. Đặt chứng thư **công khai** của CA nội bộ (định dạng PEM) vào đây, ví dụ `ca.crt`. Không đặt khóa riêng.
2. Khai báo `EMAIL_SYNC_EXTRA_CA_PATH=/app/certs/mail-ca/ca.crt` trong `.env`.
3. Nếu máy chủ mail nằm trong mạng nội bộ, khai báo thêm `EMAIL_SYNC_ALLOW_PRIVATE_HOSTS=true`.

CA này chỉ dùng để kiểm tra chứng thư máy chủ mail, không dùng cho chữ ký hóa đơn. Tên máy chủ trong chứng thư vẫn phải khớp; hệ thống không có tùy chọn bỏ qua lỗi chứng thư.
