# CRL ghim sẵn (`certs/crl`)

Thư mục này giữ các CRL công khai, nguyên bản và còn chữ ký, do Root CA quốc gia phát hành. Khi một CA trung gian hết hạn, CRL phát hành sau đó không còn tự chứng minh được CA chưa bị thu hồi tại thời điểm ký của hóa đơn cũ. Cặp CRL liền kề trước và sau ngày hết hạn chứng minh được điều đó (RFC 5280 §3.3).

| Tệp | Tổ chức phát hành | Số CRL | Phát hành (UTC) | SHA-256 (8 ký tự đầu) | Nguồn |
| --- | --- | --- | --- | --- | --- |
| `vnrca256-29.crl` | Vietnam National Root CA | 29 | 2026-12-16 08:58:30 | `1C067B7D` | `https://rootca.gov.vn/crl/vnrca256.crl` |

- Chữ ký của mọi CRL được kiểm tra lại bằng khóa của CA phát hành mỗi lần sử dụng, nên tệp bị sửa hoặc giả mạo sẽ bị bỏ qua.
- Khi chạy, backend tự lưu CRL mới vào `CA_CRL_ARCHIVE_PATH` (volume `crl_archive`). Không xóa volume này. Root CA phát hành CRL khoảng 6 tháng một lần; nếu hệ thống bỏ lỡ một kỳ, hãy tải tệp về và đặt vào thư mục này với tên `<tên-gốc>-<số-CRL>.crl`, rồi khởi động lại backend.
- CRL số 28 (trước ngày `MISA-CA RS` cũ hết hạn 2026-12-03) không còn được công bố. Nếu tìm lại được bản gốc có chữ ký, thêm vào đây rồi chạy lại hậu kiểm để các hóa đơn ký bằng CA đó được xác minh.
