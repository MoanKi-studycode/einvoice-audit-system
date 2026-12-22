# E-Invoice Audit & Reconciliation System

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![React 18](https://img.shields.io/badge/React-18.3-61DAFB?logo=react&logoColor=black)](https://react.dev/)
[![TypeScript](https://img.shields.io/badge/TypeScript-5.6-3178C6?logo=typescript&logoColor=white)](https://www.typescriptlang.org/)
[![PostgreSQL 16](https://img.shields.io/badge/PostgreSQL-16-4169E1?logo=postgresql&logoColor=white)](https://www.postgresql.org/)
[![MinIO](https://img.shields.io/badge/MinIO-S3%20Storage-C72E49?logo=minio&logoColor=white)](https://min.io/)
[![Docker Compose](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)](https://docs.docker.com/compose/)
[![CI](https://github.com/MoanKi-studycode/einvoice-audit-system/actions/workflows/ci.yml/badge.svg)](https://github.com/MoanKi-studycode/einvoice-audit-system/actions/workflows/ci.yml)

> **Hệ thống Kiểm tra, Xác thực Chữ ký số, Đối chiếu PDF ↔ XML & Lưu trữ Hóa đơn Điện tử** theo quy chuẩn Việt Nam (**Nghị định 254/2026/NĐ-CP** và **Thông tư 91/2026/TT-BTC** từ 01/07/2026; **Nghị định 123/2020/NĐ-CP**, sửa đổi bởi **Nghị định 70/2025/NĐ-CP**, cho hóa đơn lập trước đó; Quyết định 1450/QĐ-TCT & 1510/QĐ-TCT).

---

## Tổng quan bài toán

Trong thực tế kế toán tại doanh nghiệp nhỏ và hộ kinh doanh ở Việt Nam, hóa đơn điện tử sau khi được Tổng cục Thuế (CQT) cấp mã thường được lưu rời rạc giữa bản hiển thị **PDF** và tệp pháp lý gốc **XML**, dễ phát sinh các rủi ro:
- Bản PDF bị chỉnh sửa số tiền hoặc nội dung sai lệch so với tệp XML gốc đã ký số.
- Chữ ký số XMLDSig bị hỏng toàn vẹn, chứng thư số hết hạn tại thời điểm ký hoặc không thuộc chuỗi tin cậy CA Việt Nam.
- Sai lệch công thức tính tiền/thuế GTGT, trùng lặp hóa đơn giữa các kỳ hoặc hạch toán nhầm hóa đơn đã bị thay thế/điều chỉnh.
- Tốn nhiều thời gian đối chiếu thủ công với bảng kê tải từ cổng `hoadondientu.gdt.gov.vn`.

**E-Invoice Audit & Reconciliation System** cung cấp cổng web tự động hóa toàn bộ quy trình kiểm tra hậu phát hành, ghép cặp PDF ↔ XML, đối chiếu CQT cuối kỳ, phân tích biến động giá và lưu trữ tệp gốc bất biến theo kiến trúc **Clean Architecture**.

---

## Tính năng cốt lõi

### 1. Tiếp nhận tệp an toàn & Tự động ghép cặp PDF ↔ XML
- **Tải lên lẻ hoặc hàng loạt** tệp `.xml`, `.pdf` và gói nén `.zip` theo chiều **Đầu vào (`INPUT`)** hoặc **Đầu ra (`OUTPUT`)**.
- **Lớp phòng vệ tệp đầu vào (`FileSecurityGuard`):**
  - Kiểm tra **Magic Bytes** thực tế của tệp (`%PDF-`, `PK\x03\x04`, `<?xml`/`<HDon`/`<TDiep`), từ chối tệp giả mạo phần mở rộng.
  - Chống **Zip Slip** (chặn đường dẫn chứa `..` hoặc thoát thư mục đích) và **Zip Bomb** (giới hạn mặc định `10 MB` cho mỗi tệp XML/PDF, kể cả tệp trong ZIP, `50 MB` giải nén/ZIP và tối đa `200` tệp/ZIP trong quá trình đọc stream). Toàn bộ một lô tải lên còn bị giới hạn cộng dồn `UPLOAD_MAX_BATCH_FILES` (mặc định `500` tệp/entry) và `UPLOAD_MAX_BATCH_UNCOMPRESSED_MB` (mặc định `200 MB` giải nén) để nhiều ZIP nhỏ nén sâu không làm cạn RAM; vi phạm bị từ chối cả lô và ghi `SECURITY_REJECTED`.
  - Chống **XXE & XML Bomb** (`DtdProcessing.Prohibit`, `XmlResolver = null`, `MaxCharactersInDocument = 10_000_000`).
- **Hỗ trợ đa nhà cung cấp hóa đơn Việt Nam** (MISA, VNPT, Viettel, EVN...): tự động nhận diện cả cấu trúc `<HDon>` trực tiếp, `<TDiep><DLieu><HDon>`, cũng như hóa đơn khởi tạo từ máy tính tiền theo Phụ lục I Thông tư 91/2026/TT-BTC và QĐ1450 (ký tự thứ 4 của `KHHDon` là `M`, ví dụ `C26MAA`, hoặc `MCCQT` bắt đầu bằng `M1-`/`M2-`). `KHMSHDon` chỉ là loại hóa đơn (`1` GTGT, `2` bán hàng), nên hóa đơn bán hàng có mã như `2/C26TAA` vẫn bắt buộc chữ ký số CQT.
- **Tự động ghép cặp PDF ↔ XML** theo khóa nghiệp vụ `(seller_tax_code, template_code, serial_code, invoice_number)` hoặc mã tra cứu (`DLHDon/@Id`):
  - Chỉ tải lên PDF → tạo bản ghi trạng thái `PENDING_XML` kèm gợi ý tải XML gốc để bổ sung sau.
  - PDF dạng ảnh/scan không đọc được văn bản → chuyển sang `MANUAL_REVIEW` cho phép kế toán nhập khóa thủ công và tự động ghép cặp khi có XML.

### 2. Quy trình kiểm tra 5 lớp & Đối chiếu PDF ↔ XML
Mỗi tệp XML hợp lệ được đi qua 5 bước kiểm tra độc lập kèm bước đối chiếu bản hiển thị PDF:
1. **Chữ ký số người bán (`SIGNATURE`):** Xác thực toàn vẹn toán học bằng `.NET Native Cryptography` (`SignedXml.CheckSignature` với `PreserveWhitespace = true` để bảo toàn chuẩn hóa C14N). Chữ ký bắt buộc có `<Reference>` bao trọn đúng `<DLHDon>` mà hệ thống đọc: trỏ thẳng `<DLHDon>`, trỏ phần tử tổ tiên như `<HDon>`, hoặc `URI=""`; chỉ chấp nhận transform C14N/enveloped-signature (không XPath/XSLT). `Id` được tra bằng duyệt DOM và so khớp chính xác `Id`/`ID`/`id` (ký tự `[A-Za-z0-9._-]`, chấp nhận `Id` bắt đầu bằng chữ số như `50TESTAB031M` của MISA meInvoice), `Id` trùng lặp bị từ chối (chống XML Signature Wrapping, `SIGNATURE_MISSING_INVOICE_REFERENCE`); tệp có nhiều hơn một `<DLHDon>` là `FAIL` dù một bản được ký đúng (`SIGNATURE_MULTIPLE_INVOICE_DATA`); hóa đơn có mã CQT bắt buộc có chữ ký `<CQT>` hợp lệ (`CQT_SIGNATURE_MISSING_FOR_CODED_INVOICE`), hóa đơn máy tính tiền không bị báo lỗi giả. Chứng thư của chữ ký `<CQT>` phải nối tới Root trong kho tin cậy CQT riêng `certs/cqt-ca/` và cấp cho Cơ quan Thuế: chứng thư tự ký hoặc mạo danh "Tổng cục Thuế" (`CQT_CERT_SELF_SIGNED`, `CQT_CERT_UNTRUSTED`, `CQT_ISSUER_MISMATCH`, `CQT_IDENTITY_MISMATCH`) → `FAIL`; kho CQT chưa có Root VGCA (`CQT_TRUST_ANCHOR_MISSING`) → `WARNING`, không bao giờ `PASS`. Hỗ trợ ánh xạ CCCD 12 số của hộ kinh doanh với MST 10 số cũ trên chứng thư số (`MST_12_TO_10_MAPPED`).
2. **Thời điểm ký số (`SIGNING_TIME`):** Đọc `<SigningTime>` không phụ thuộc namespace (`LocalName == "SigningTime"` để xử lý tình huống reset `xmlns=""` trong XML nhà cung cấp Việt Nam). Chỉ tin `SigningTime` nằm trong phần tử được một `<Reference>` của `<SignedInfo>` người bán ký; giá trị không được ký (`SIGNING_TIME_NOT_SIGNED`), thiếu (`SIGNING_TIME_MISSING`) hoặc nhiều giá trị mâu thuẫn (`SIGNING_TIME_AMBIGUOUS`) bị bỏ qua, trả `WARNING` và chuỗi chứng thư được đánh giá tại thời điểm hiện tại, nên không thể lùi ngày ký để vượt kiểm tra chứng thư hết hạn/thu hồi. Đối chiếu `NotBefore ≤ SigningTime ≤ NotAfter` và tính hợp lý so với ngày lập (`NLap`).
3. **Chuỗi chứng thư số CA Việt Nam (`CA_CHAIN`):** Kiểm tra `X509Chain` theo chế độ `X509ChainTrustMode.CustomRootTrust` với kho chứng thư công khai tại `certs/vn-ca/` tại thời điểm ký đã được xác thực (`VerificationTime = SigningTime`). Lớp này **fail-closed**: chỉ `PASS` khi chuỗi hợp lệ **và** đã kiểm tra được trạng thái thu hồi. Chứng thư bị thu hồi (`CA_CERT_REVOKED`), chuỗi sai (`CA_CHAIN_INVALID`), chuỗi kết thúc ở Root tự ký không có trong kho (`CA_UNTRUSTED_ROOT`) hoặc mạo danh tên một CA trong kho mà không được khóa của CA đó ký (`CA_ISSUER_MISMATCH`) → `FAIL`. Không xác định được trạng thái thu hồi (`CA_REVOCATION_UNKNOWN`), đơn vị cấp chứng thư không có trong kho (`CA_UNKNOWN_ISSUER`, nêu rõ nếu tên trùng một CA trong kho nhưng DN khác), không dựng được chuỗi (`CA_UNVERIFIED_OFFLINE`) hoặc tắt kiểm tra (`CA_REVOCATION_NOT_CHECKED`) → `WARNING`, không bao giờ `PASS`. Chế độ `CA_REVOCATION_MODE` mặc định `Online` (OCSP/CRL, timeout `CA_REVOCATION_TIMEOUT_SECONDS`); `Offline` dùng CRL đã lưu; `NoCheck` chỉ dùng cho môi trường phát triển. Với hóa đơn lịch sử, khi `X509Chain` không tự lấy được CRL/OCSP (ví dụ CDP chỉ có `https://` như `rootca.gov.vn`), hệ thống đối chiếu thêm CRL/OCSP hiện hành theo RFC 5280: không nằm trong CRL/OCSP `Good` có hiệu lực cho thời điểm ký → `PASS`; bị thu hồi trước hoặc đúng thời điểm ký → `FAIL CA_CERT_REVOKED`; bị thu hồi sau thời điểm ký → `WARNING CA_CERT_REVOKED_AFTER_SIGNING`; không hỏi được máy chủ CA → `WARNING CA_REVOCATION_UNKNOWN`; CA trung gian đã hết hạn và không còn CRL nào chứng minh được trạng thái tại thời điểm ký → `WARNING CA_REVOCATION_EVIDENCE_EXPIRED` (chạy lại hậu kiểm không thay đổi kết quả). Để tránh trường hợp này, hệ thống tự lưu CRL đã xác minh chữ ký của các CA vào volume `crl_archive`, kèm bản ghim sẵn trong `certs/crl/`.
4. **Công thức kế toán & Thuế GTGT (`MATH`):** Sử dụng hoàn toàn kiểu `decimal` (`DECIMAL(18,2)` cho tiền tệ, `DECIMAL(18,6)` cho số lượng), kiểm tra thành tiền từng dòng, tổng chiết khấu, tổng thuế GTGT, tổng thanh toán theo sai số làm tròn cấu hình được.
   - Hàng khuyến mại (`TChat=2`) không bị báo lỗi oan; dòng chiết khấu thương mại (`TChat=3`) giảm giá tính thuế và trừ cả thuế GTGT của chính dòng đó.
   - Đối chiếu bảng tổng hợp theo thuế suất `<THTTLTSuat><LTSuat>` với các dòng hàng cùng `TSuat` (`VAT_RATE_SUMMARY_MISMATCH`).
   - Kiểm tra MST người mua (hóa đơn đầu vào) và MST người bán (hóa đơn đầu ra) so với doanh nghiệp.
   - Tự động liên kết và cập nhật trạng thái hóa đơn gốc (`REPLACED` / `ADJUSTED`) khi phát hiện thẻ `<TTHDLQuan>`.
5. **Tra cứu trạng thái MST đối tác (`TAX_CODE`):** Tích hợp VietQR Business API theo nguyên tắc tối thiểu hóa dữ liệu (chỉ gửi duy nhất chuỗi MST, không gửi nội dung hay giá trị hóa đơn), có bộ nhớ đệm `partner_tax_cache` 30 ngày, timeout 5 giây và nút thử lại (`retry-checks`) khi dịch vụ ngoài gián đoạn.
6. **Đối chiếu nội dung PDF ↔ XML (`PDF_CROSSCHECK`):** Trích xuất văn bản PDF bằng `UglyToad.PdfPig` + Regex, so sánh MST người bán, ký hiệu, số hóa đơn và tổng tiền thanh toán với XML gốc; mọi sai lệch số tiền hoặc số hóa đơn lập tức cảnh báo đỏ `INVALID`. Mã CQT in trên PDF khác `MCCQT` trong XML → `WARNING` (`PDF_MCCQT_MISMATCH`). MST, tên người mua hoặc số lượng, đơn giá, thành tiền từng dòng hàng khác XML → `WARNING` (`PDF_CONTENT_MISMATCH`). Chỉ phần chữ được so sánh, nên hình ảnh hoặc chữ vẽ đè lên PDF không bị phát hiện.

**Hóa đơn ngoại tệ:** cột `total_*` giữ nguyên tệ đúng như in trên hóa đơn, cột `total_*_vnd` quy đổi theo tỷ giá `TGia`. Mọi phép cộng (Danh sách, Báo cáo, Excel) chỉ cộng giá trị VND; hóa đơn ngoại tệ thiếu tỷ giá được báo `EXCHANGE_RATE_MISSING` và đếm riêng (`unconvertedInvoiceCount`), không bao giờ cộng thẳng nguyên tệ vào VND.

**Lịch sử hậu kiểm:** mỗi lần kiểm tra lại (`retry-checks`, đính kèm XML, ghép cặp PDF, nhập khóa thủ công) tạo một lượt mới `audit_checks.run_no`; lượt cũ và dòng hàng cũ được xóa mềm, không xóa cứng. `GET /api/v1/invoices/{id}/audit-history` trả về toàn bộ các lượt.

### 3. Đối chiếu CQT cuối kỳ, Báo cáo & Xuất dữ liệu
- **Đối chiếu cuối kỳ với Tổng cục Thuế:** Tiếp nhận cả bảng kê Excel (`.xlsx` đọc qua `ClosedXML`) và gói `.zip` chứa XML xuất từ `hoadondientu.gdt.gov.vn`, phân tách thành 3 nhóm trực quan: **Khớp hoàn toàn**, **Thiếu trong hệ thống**, **Lệch số tiền / Thiếu trên CQT** và lưu lịch sử từng phiên. Hóa đơn đã hủy hoặc bị thay thế trên CQT được so khớp theo trạng thái, không chỉ theo số tiền.
- **Bảng dữ liệu có lọc và tìm kiếm nhanh** ở Danh sách hóa đơn (tìm phía server không phân biệt dấu và hoa/thường, ví dụ `gia lap` khớp `Giả Lập`, `dien luc` khớp `Điện lực`), Người dùng, Nhật ký, kết quả Đối chiếu và Bất thường giá; thao tác nguy hiểm (xóa, khóa tài khoản, thu hồi phiên) luôn hỏi lại bằng hộp thoại cảnh báo đỏ.
- **Dashboard phân tích & Cảnh báo sớm:** Biểu đồ xu hướng giá trị hóa đơn theo tháng (loại trừ hóa đơn đã xóa, bị thay thế, đã hủy), top đối tác, cảnh báo **biến động đơn giá bất thường** vượt ngưỡng cấu hình (mặc định `30%` cho công ty mới; công ty đã lưu ngưỡng thì giữ nguyên), và cảnh báo **chứng thư số đầu ra sắp hết hạn** (`30 / 14 / 7` ngày).
- **Xuất bảng kê & Lưu trữ:** Xuất bảng kê kế toán chuẩn Excel (`.xlsx`) có tùy chọn lọc chỉ các hóa đơn đã xác thực (`onlyVerified`), và xuất gói `.zip` hóa đơn được phân thư mục tự động theo `YYYY/MM/{SellerTaxCode}/`.

- **Radar rủi ro thuế (`/risk-radar`):** rà soát hóa đơn đã lưu theo quy định 2025–2026, chỉ đọc, không chạy lại hậu kiểm và không đổi trạng thái hóa đơn.
  - *Theo luật:* hóa đơn từ 5 triệu đồng ghi tiền mặt, nhiều hóa đơn cùng người bán trong ngày cộng lại vượt ngưỡng, ký số sau ngày làm việc tiếp theo, hóa đơn ghi nhận đã hủy. Mỗi cảnh báo kèm điều khoản áp dụng theo ngày lập và đường dẫn Công báo.
  - *Bất thường:* đơn giá lệch trung vị, nhà cung cấp thay thế/điều chỉnh nhiều hoặc hay ký ngoài giờ, dải số chưa liên tục.
  - Quản trị viên chỉnh ngưỡng, giờ làm việc và **ngày nghỉ lễ** ở "Thông tin doanh nghiệp". Danh sách ngày nghỉ ban đầu để trống, cần khai báo để thời hạn ký quanh dịp lễ được tính đúng.
  - Đây là công cụ hỗ trợ rà soát, không phải kết luận vi phạm và không thay thế tư vấn pháp lý hoặc tư vấn thuế.

- **Xác nhận chứng từ thanh toán (hóa đơn mua vào):** ở trang chi tiết hóa đơn, Quản trị viên và Kế toán ghi nhận đã có chứng từ chuyển khoản (bắt buộc mã chứng từ và ngày thanh toán), đã trả tiền mặt, hoặc hủy xác nhận. Màn hình tách riêng "Hình thức ghi trên hóa đơn" và "Xác nhận của kế toán". Mỗi lần đổi đều giữ lịch sử và ghi nhật ký `PAYMENT_CONFIRM`; không đổi kết quả hậu kiểm. Quản lý chỉ xem, số tài khoản/CCCD trong ghi chú được che.
- **Bảng ước tính khấu trừ GTGT (`/vat-estimate`):** theo tháng, quý hoặc năm, chia hóa đơn thành các nhóm Đủ điều kiện ngay, Đã có chứng từ, Đang treo, Bị loại và Chưa đánh giá được theo Điều 26 Nghị định 181/2025/NĐ-CP. Hiện số thuế ước tính phải nộp hoặc còn được khấu trừ, kèm kịch bản nếu bổ sung đủ chứng từ. Kế toán xác nhận chứng từ cho nhiều hóa đơn ngay trên màn hình; khi đã xác nhận chuyển khoản, Radar bỏ cảnh báo tiền mặt của tờ đó. Hóa đơn chờ XML hoặc chờ kiểm tra thủ công để riêng, nên số liệu có thể khác Dashboard. Đây là bảng hỗ trợ rà soát, không thay thế tờ khai thuế.
- **Ba mẫu bảng kê Excel (Dashboard):** bảng kê hóa đơn tiêu chuẩn như trước; "Bảng kê đối chiếu nội bộ theo thuế suất (hỗ trợ lập tờ khai 01/GTGT trên HTKK)" gồm sheet bán ra và mua vào, chia nhóm KCT, 0%, 5%, 8%, 10%, KKKNT, có dòng cộng từng nhóm; "Bảng kê chi tiết theo dòng hàng (Flat Accounting Excel)" là một sheet phẳng, mỗi dòng hàng một dòng, để tự ánh xạ cột khi nhập vào phần mềm kế toán. Hai mẫu mới bỏ hóa đơn không hợp lệ, trừ dòng chiết khấu, đọc lại XML gốc cho hóa đơn tải lên trước đây và để riêng phần không xác định được thuế suất. Tổng VND của ba tệp khớp nhau. Đây là bảng kê nội bộ, không phải phụ lục nộp kèm tờ khai hay mẫu nhập của phần mềm nào.
- **Phương pháp tính thuế GTGT:** Quản trị viên chọn Khấu trừ hoặc Trực tiếp ở "Thông tin doanh nghiệp". Công ty chưa chọn được tạm coi là Khấu trừ và có nhắc nhở.

- **Hồ sơ chứng cứ hậu kiểm (`.zip`):** nút "Xuất hồ sơ chứng cứ" ở trang chi tiết hóa đơn, dành cho Quản trị viên và Kế toán.
  - *Trong gói:* "Biên bản Kết quả Hậu kiểm" dạng PDF, tệp XML/PDF gốc, CRL trong kho lưu trữ và `manifest.json` ghi SHA-256 của từng tệp.
  - *Không chạy lại hậu kiểm:* biên bản chỉ ghi lại kết quả đã lưu. Tệp gốc lệch mã băm lúc tải lên thì hệ thống không xuất gói.
  - *Nêu rõ phần thiếu:* chỉ ghi "đã dùng" với CRL được hậu kiểm ghi lại mã băm. Hóa đơn hậu kiểm trước bản này chỉ có CRL cùng nơi cấp.
  - *Giới hạn:* đây là hồ sơ kỹ thuật nội bộ, chưa có dấu thời gian độc lập, không phải văn bản công chứng hoặc chứng thực.
  - *Tự kiểm tra:* giải nén, tính SHA-256 của từng tệp (ví dụ `sha256sum`) rồi so với `manifest.json`. Mã băm của chính `manifest.json` nằm trong nhật ký hệ thống, mục `DOWNLOAD`.

### 3b. Nhận hóa đơn qua email (Phase 3B)
- **Cấu hình hộp thư (Issue #108, chỉ `ADMIN`, menu *Quản trị hệ thống → Đồng bộ email*):** hỗ trợ **Gmail** (bật xác minh 2 bước, dùng *Mật khẩu ứng dụng*) và **mail doanh nghiệp** dùng IMAP qua TLS (cổng 993) bằng mật khẩu. Microsoft 365 và Outlook.com không hỗ trợ vì cần OAuth2.
- **Mật khẩu hộp thư được mã hóa AES-256-GCM** bằng khóa `EMAIL_CREDENTIAL_KEY` trước khi lưu vào `email_sync_configs`. Bản mã gắn với đúng công ty và dòng cấu hình nên chép sang dòng khác không giải mã được. API không bao giờ trả mật khẩu hay bản mã (chỉ `hasPassword`), `audit_logs` và log ứng dụng không chứa mật khẩu. Đổi máy chủ, cổng hoặc tên đăng nhập bắt buộc nhập lại mật khẩu.
- **Kết nối an toàn:** chỉ TLS ngay từ đầu, không có tùy chọn bỏ qua lỗi chứng thư, chặn máy chủ trỏ về địa chỉ nội bộ (loopback, IP riêng, link-local) trừ khi bật `EMAIL_SYNC_ALLOW_PRIVATE_HOSTS`, mở thư mục ở chế độ chỉ đọc. Nút **Kiểm tra kết nối** báo rõ sai đăng nhập, không kết nối được, chứng thư không hợp lệ, không thấy thư mục hoặc máy chủ bị chặn.
- Chưa khai báo khóa thì hệ thống vẫn chạy bình thường, chỉ màn hình đồng bộ email báo chưa sẵn sàng.
- **Đồng bộ hóa đơn từ email (Issue #109, `ADMIN` và `ACCOUNTANT`, menu *Hóa đơn từ email*):** nút **Đồng bộ ngay** đưa một lượt đồng bộ vào hàng chờ; đồng bộ tự động theo chu kỳ chỉ chạy khi máy chủ đặt `EMAIL_SYNC_ENABLED=true` (mặc định tắt). Mỗi hộp thư chỉ chạy một lượt tại một thời điểm.
  - *Chỉ đọc:* mở thư mục ở chế độ chỉ đọc, không xóa, không di chuyển, không đánh dấu đã đọc. Đọc thư từ ngày đã cấu hình, tối đa `EMAIL_SYNC_MAX_MESSAGES_PER_RUN` (200) thư mỗi lượt.
  - *Không nạp trùng:* mỗi thư được ghi một lần vào `email_sync_messages` theo hộp thư, thư mục, `UIDVALIDITY` và UID nên lượt sau không đọc lại. Nếu máy chủ mail đổi `UIDVALIDITY`, các thư được đọc lại nhưng kiểm tra trùng của luồng tải lên (cùng mã băm, cùng khóa hóa đơn) chỉ đánh dấu "Trùng" chứ không tạo hóa đơn mới.
  - *Cùng luồng với tải lên thủ công:* tệp `.xml`, `.pdf`, `.zip` đính kèm (kể cả trong thư chuyển tiếp) được nạp là **hóa đơn đầu vào** qua đúng các bước kiểm tra an toàn (magic bytes, XXE, Zip Slip, Zip Bomb) và hậu kiểm 5 lớp. Tệp độc hại chỉ làm thư đó bị từ chối, worker vẫn chạy tiếp. Thư lớn hơn `EMAIL_SYNC_MAX_MESSAGE_MB` (25 MB) không được tải về. Lỗi tạm thời được thử lại tối đa 3 lần.
  - *Tài khoản hệ thống:* hóa đơn nạp từ email do tài khoản "Đồng bộ email" riêng của công ty tạo. Tài khoản này không đăng nhập được, không có mật khẩu dùng được và không hiện trong danh sách người dùng.
  - *Lịch sử đồng bộ:* bảng các lượt (thời điểm, chạy tay hay theo lịch và ai bấm, trạng thái, số thư, số tệp đã nạp/trùng/bị từ chối), tự cập nhật khi đang chạy. Bấm *Chi tiết* để xem từng thư (người gửi, tiêu đề, ngày, dung lượng, kết quả, lý do từ chối bằng tiếng Việt) và liên kết tới hóa đơn đã nạp.
  - Sai mật khẩu thì đồng bộ tự động tạm dừng tới khi quản trị viên lưu lại cấu hình; lỗi kết nối liên tiếp làm giãn thời gian chờ (tối đa 16 chu kỳ). Hiện chưa có danh sách người gửi được phép: mọi người gửi đều được đọc, các kiểm tra an toàn khi tải lên vẫn áp dụng.

### 4. Cơ sở dữ liệu, Xóa mềm & Nhật ký
- **Không có khóa ngoại vật lý:** cơ sở dữ liệu có **0** ràng buộc `FOREIGN KEY` và không có `ON DELETE CASCADE`. Quan hệ vẫn được mô hình hóa trong EF Core; toàn vẹn tham chiếu được kiểm tra ở tầng ứng dụng (`ApplicationReferentialIntegrityInterceptor`, lỗi `409 REFERENCED_RECORD_NOT_FOUND`) và các luồng ghi nhiều bước chạy trong một giao dịch.
- **Bộ 5 cột log thao tác** trên mọi bảng nghiệp vụ (`companies`, `users`, `invoices`, `invoice_items`, `invoice_files`, `audit_checks`, `partner_tax_cache`, `reconciliation_sessions`, `email_sync_configs`, `email_sync_logs`, `email_sync_messages`): `deleted`, `created_date`, `created_user`, `updated_date`, `updated_user`. Giá trị chỉ do `AuditableEntitySaveChangesInterceptor` gán từ JWT và đồng hồ máy chủ; giá trị client gửi lên bị ghi đè.
- **Không xóa cứng (Immutable Archival):** mọi lệnh xóa trở thành `deleted = true`. Xóa hóa đơn bắt buộc nhập lý do (`deleted_reason`, `deleted_by`, `deleted_at`) và không bao giờ xóa tệp gốc trong MinIO. Admin xem và khôi phục hóa đơn đã xóa mềm (`POST /api/v1/invoices/{id}/restore`, `409` nếu đã có hóa đơn trùng khóa đang hoạt động). Ngoại lệ duy nhất là dữ liệu bảo mật không mang lịch sử nghiệp vụ: `revoked_refresh_tokens` (xóa khi token hết hạn) và `login_throttles` (xóa sau 1 ngày không hoạt động).
- **Cho phép tải lên lại sau khi xóa mềm:** mọi chỉ mục duy nhất là Partial Unique Index `WHERE deleted = false` (ví dụ `ux_invoices_unique_active`), kết hợp lưu trữ định danh theo nội dung trên MinIO (`{companyId}/{yyyy}/{MM}/{sha256}.{ext}`) và chỉ mục duy nhất `(invoice_id, object_key)` trên `invoice_files`, nên có thể xóa hóa đơn tải nhầm chiều rồi tải lại đúng cặp XML/PDF mà vẫn giữ dấu vết cũ.
- **Nhật ký hệ thống (`audit_logs`):** chỉ ghi thêm (append-only) mọi sự kiện đăng nhập, tải lên, xác minh, xóa/khôi phục hóa đơn, tải tệp, đối chiếu CQT, thay đổi cấu hình/người dùng, cảnh báo tệp không an toàn và phát hiện dùng lại refresh token.

### 5. Phân quyền & Bảo mật phiên đăng nhập
- **RBAC 3 vai trò:** `ADMIN`, `ACCOUNTANT`, `OWNER` (chỉ xem báo cáo, hóa đơn và kết quả các phiên đối chiếu CQT; giao diện ẩn mọi thao tác không thuộc quyền). `DataMaskingService` che CCCD 12 số và số tài khoản ngân hàng với vai trò không đủ quyền. Chỉ `ADMIN`/`ACCOUNTANT` được tải tệp XML/PDF gốc, xem trước PDF và xuất ZIP; `OWNER` nhận `403` vì tệp gốc không thể che dữ liệu.
- **JWT Access Token + HttpOnly Refresh Token Cookie** (`SameSite=Strict`). Refresh token xoay vòng **nguyên tử** trên PostgreSQL (`INSERT ... ON CONFLICT DO NOTHING`, không cần Redis): token đã dùng mà bị gửi lại → `401 REFRESH_TOKEN_REUSED`, thu hồi toàn bộ phiên của tài khoản và ghi audit `REFRESH_TOKEN_REUSE`.
- **Khoảng ân hạn F5:** nếu trình duyệt bấm F5 liên tiếp và gửi lại token vừa xoay vòng trong vòng `AUTH_REFRESH_REUSE_GRACE_SECONDS` giây (mặc định `5`, tối đa `30`, `0` = tắt) từ **cùng IP và User-Agent**, máy chủ trả lại đúng token kế nhiệm đã cấp (không tạo chuỗi token mới). Ngoài cửa sổ, khác IP/trình duyệt, hoặc token đời cũ hơn vẫn bị coi là dùng lại.
- **Thu hồi tức thì:** token mang claim `sv = users.session_version`. Khóa tài khoản, đổi vai trò, đặt lại mật khẩu hoặc xóa người dùng tăng `session_version`, mọi access/refresh token cũ bị từ chối (`401 SESSION_REVOKED`).
- **Chống dò mật khẩu:** giới hạn tần suất theo IP cho `/login` và `/refresh` (`429 RATE_LIMITED`), đếm đăng nhập sai theo tài khoản+IP và theo tài khoản (`429 LOGIN_TEMPORARILY_LOCKED` + `Retry-After`), phản hồi giống nhau dù e-mail có tồn tại hay không. IP client chỉ lấy từ `X-Forwarded-For` khi request đi qua proxy tin cậy khai báo tường minh trong `TRUSTED_PROXIES`/`TRUSTED_PROXY_NETWORKS`. Hệ thống không mặc định tin loopback: nếu reverse proxy chạy cùng máy, cần khai báo `TRUSTED_PROXIES=127.0.0.1`. Nếu để trống cả hai biến, header `X-Forwarded-*` bị bỏ qua và backend ghi cảnh báo khi khởi động.

---

## Kiến trúc hệ thống & Tech Stack

### Sơ đồ kiến trúc

```mermaid
flowchart LR
    subgraph Client["Web Portal (React 18 + TypeScript + Ant Design v5)"]
        UI["Upload / Invoices / Reconciliation / Reports / Admin"]
    end

    subgraph API["ASP.NET Core 8 Web API (Clean Architecture)"]
        MW["JWT Auth + RFC 7807 ProblemDetails Middleware"]
        ING["FileSecurityGuard (Magic Bytes / Zip Slip / Zip Bomb)"]
        XML["XmlAuditEngine (Parser + SignedXml + X509Chain + Math)"]
        PDF["PdfPig Extractor & PDF-XML Cross-Checker"]
        REC["GDT Reconciliation Engine (Excel & ZIP XML)"]
        RPT["ClosedXML Excel Export & Analytics"]
    end

    subgraph Storage["Data & Object Storage"]
        PG[("PostgreSQL 16 (Partial Unique Index + JSONB)")]
        MINIO[("MinIO S3 Object Storage")]
        CA["Local VN CA Trust Store (/app/certs/vn-ca)"]
        CQTCA["Local CQT Trust Store (/app/certs/cqt-ca)"]
    end

    subgraph External["External Verification"]
        VQR["VietQR Business API (Tax Code Only)"]
    end

    UI -->|"HTTPS REST + JWT + Multipart"| MW
    MW --> ING
    ING -->|"Content-Addressed SHA-256"| MINIO
    ING --> XML
    ING --> PDF
    XML -->|"CustomRootTrust (seller)"| CA
    XML -->|"CustomRootTrust (CQT)"| CQTCA
    XML -->|"Tax Code Lookup + 30d Cache"| VQR
    XML --> PG
    PDF --> PG
    REC --> PG
    RPT --> PG
    RPT -->|"XLSX / ZIP Stream"| UI
```

### Tech Stack

| Tầng | Công nghệ & Thư viện thực tế | Phiên bản |
| :--- | :--- | :--- |
| **Backend Runtime** | C# / .NET 8 (ASP.NET Core Web API, Clean Architecture) | `net8.0` |
| **ORM & Database** | PostgreSQL 16 + EF Core (`Npgsql.EntityFrameworkCore.PostgreSQL`, `EFCore.NamingConventions`) | `8.0.11` / `8.0.3` |
| **XML & Digital Signature** | .NET Native Cryptography (`System.Security.Cryptography.Xml`, `SignedXml`, `X509Chain`) | `8.0.5` |
| **PDF Extraction** | `PdfPig` (`UglyToad.PdfPig`) | `0.1.16` |
| **Excel Read / Write** | `ClosedXML` | `0.104.2` |
| **Email (IMAP)** | `MailKit` (chỉ TLS, Phase 3B) | `4.18.2` |
| **Object Storage** | MinIO S3-compatible (`Minio` .NET SDK) | `6.0.4` |
| **Validation & Auth** | `FluentValidation.AspNetCore`, `JwtBearer` + HttpOnly Refresh Cookie | `11.3.0` / `8.0.11` |
| **Frontend** | React, TypeScript (`strict: true`), Vite, Ant Design v5 | `18.3.1` / `5.6.3` / `5.4.11` / `5.22.2` |
| **Data Fetching & Charts** | TanStack Query v5, Axios, Recharts, React Router v6, Day.js | `5.60.5` / `1.7.7` / `2.13.3` |
| **Containerization** | Docker Compose (`postgres:16`, `minio`, `backend`, `frontend` Nginx `1.27-alpine`) | Docker Compose v2 |

---

## Cấu trúc thư mục

```text
einvoice-audit-system/
├── ARCHITECTURE.md                         # Đặc tả kiến trúc, lược đồ PostgreSQL & API
├── PRD.md                                  # Đặc tả yêu cầu nghiệp vụ & edge cases
├── .github/workflows/ci.yml                # CI: build, Unit + Integration Tests (PostgreSQL/MinIO), typecheck & build Frontend
├── docker-compose.yml                      # Khởi chạy trọn bộ PostgreSQL, MinIO, Backend, Frontend
├── .env.example                            # Mẫu biến môi trường (không chứa bí mật thật)
├── certs/
│   ├── vn-ca/                              # Kho chứng thư công khai Root/Intermediate CA Việt Nam (.cer/.crt)
│   └── cqt-ca/                             # Kho tin cậy RIÊNG cho chữ ký Cơ quan Thuế (Root VGCA)
├── backend/
│   ├── EInvoiceAudit.sln
│   ├── Dockerfile
│   ├── src/
│   │   ├── EInvoiceAudit.Domain/           # Entities, Enums, ValueObjects (InvoiceKey), Exceptions (0 NuGet deps)
│   │   ├── EInvoiceAudit.Application/      # Interfaces, DTOs, Validators, Features (Upload, Invoices, Reconciliation, Reports, Admin, Auth)
│   │   ├── EInvoiceAudit.Infrastructure/   # AppDbContext, EF Configurations, Migrations, MinIO, XmlAudit, PdfPig, ClosedXML, VietQR, Security
│   │   └── EInvoiceAudit.Api/              # Thin Controllers, GlobalExceptionMiddleware (RFC 7807), StartupInitializationService
│   └── tests/
│       ├── EInvoiceAudit.UnitTests/        # 201 Unit Tests (xUnit + FluentAssertions, không cần hạ tầng)
│       └── EInvoiceAudit.IntegrationTests/ # 37 Integration Tests (WebApplicationFactory + PostgreSQL/MinIO thật, tự Skip khi thiếu hạ tầng)
└── frontend/
    ├── Dockerfile
    ├── nginx.conf
    ├── package.json
    └── src/
        ├── api/                            # Axios client (JWT + auto-refresh) & endpoint modules
        ├── components/                     # AppLayout, ProtectedRoute, PageLoading, StatusBadge, MaskedField, TableToolbar
        ├── context/                        # AuthContext
        ├── features/                       # auth/, upload/, invoices/, reconciliation/, reports/, admin/
        ├── types/                          # TypeScript DTO contracts
        └── utils/                          # Định dạng tiền tệ, ngày giờ Việt Nam, tải tệp
```

---

## Hướng dẫn khởi chạy nhanh (Quick Start)

### Yêu cầu môi trường
- **Docker** và **Docker Compose** (khuyên dùng để khởi chạy toàn bộ hệ thống chỉ với một lệnh).
- *(Tùy chọn, để chạy test hoặc phát triển cục bộ)* **.NET 8 SDK** và **Node.js 22+**.

### Bước 1: Tạo tệp cấu hình môi trường
```bash
cp .env.example .env
```
*(Trên Windows PowerShell: `Copy-Item .env.example .env`)*

> **Bắt buộc đổi bí mật mặc định (Issue #42):** `docker-compose.yml` chạy backend ở `ASPNETCORE_ENVIRONMENT=Production`. Ở mọi môi trường khác `Development`/`Testing`, backend **từ chối khởi động** (log `critical` nêu tên biến, không in giá trị) nếu còn giữ giá trị mặc định/placeholder của `JWT_SECRET` (phải ≥ 32 byte), `SEED_ADMIN_PASSWORD`, `POSTGRES_PASSWORD` hoặc `MINIO_SECRET_KEY`. Khi chưa có tài khoản admin, `SEED_ADMIN_PASSWORD` phải được đặt (không còn fallback `ChangeMe@123`). Sinh giá trị mạnh rồi dán vào `.env`:
>
> ```bash
> openssl rand -base64 48
> ```
> *(PowerShell: `[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))`)*
>
> Chỉ khi thử nghiệm trên máy cá nhân mới đặt `ASPNETCORE_ENVIRONMENT=Development` trong `.env` để dùng tạm giá trị mẫu (backend chỉ ghi cảnh báo).

> **Khóa mã hóa mật khẩu hộp thư (tùy chọn, Phase 3B):** chỉ cần khi dùng chức năng nhận hóa đơn qua email. Sinh khóa bằng `openssl rand -base64 32` và đặt vào `EMAIL_CREDENTIAL_KEY`. **Sao lưu khóa này tách riêng khỏi bản sao lưu cơ sở dữ liệu**: mất hoặc đổi khóa thì phải nhập lại mật khẩu mọi hộp thư. Mail server nội bộ dùng CA riêng: đặt chứng thư CA công khai vào `certs/mail-ca/` và khai báo `EMAIL_SYNC_EXTRA_CA_PATH` (xem `certs/mail-ca/README.md`).

> **Cổng PostgreSQL trên máy host:** `POSTGRES_HOST_PORT` (mặc định `5432`) là cổng Docker mở ra máy host; `POSTGRES_PORT` là cổng mà backend dùng bên trong mạng Docker và luôn giữ `5432`. Nếu máy đã có PostgreSQL cài sẵn chiếm cổng `5432`, đặt `POSTGRES_HOST_PORT=5433` trong `.env` (chỉ cổng host thay đổi) và dùng `POSTGRES_PORT=5433` khi chạy Integration Tests hoặc `dotnet ef` từ máy host.

### Bước 2 (Tùy chọn): Bổ sung chứng thư số CA Việt Nam
Repo đã có sẵn hai kho chứng thư dạng phẳng: mỗi tệp `.cer` chứa một chứng thư CA, tên viết kebab-case không dấu.
- `certs/vn-ca/` gồm 2 Root quốc gia và 13 CA trung gian của BKAV, FPT, MISA, VNPT, Viettel.
- `certs/cqt-ca/` gồm 2 Root và 6 CA trung gian VGCA.

Khi cần bổ sung CA mới, xem hướng dẫn trong [certs/vn-ca/README.md](certs/vn-ca/README.md).
- Nếu chữ ký của người bán thuộc một CA chưa có trong kho, hệ thống vẫn xác thực toàn vẹn chữ ký `SignedXml` bình thường và hiển thị cảnh báo riêng ở bước chuỗi chứng thư (`CA_UNKNOWN_ISSUER`): chưa xác minh được người ký, không nên kê khai cho tới khi CA được xác nhận và bổ sung vào kho.

Chữ ký của Cơ quan Thuế (`<DSCKS><CQT>`) được xác thực bằng một kho **riêng** `certs/cqt-ca/` (biến `CQT_CA_CERTS_PATH`), chỉ chứa Root/Intermediate CA của Ban Cơ yếu Chính phủ (VGCA). Xem [certs/cqt-ca/README.md](certs/cqt-ca/README.md).
- Nếu kho bị trống (ví dụ quên mount thư mục), mọi chữ ký CQT chỉ đạt `WARNING` (`CQT_TRUST_ANCHOR_MISSING`), không bao giờ `PASS`.
- Chuỗi tới Root VGCA chưa đủ để đạt `PASS`: chứng thư ký còn phải mang tên Cơ quan Thuế theo `CQT_SIGNER_NAMES`.
- Chữ ký CQT tự ký hoặc mạo danh "Tổng cục Thuế" luôn bị `FAIL`.

### Bước 3: Build và khởi chạy bằng Docker Compose
```bash
docker compose up -d --build
```

Khi khởi động, dịch vụ `backend` (`StartupInitializationService`) sẽ tự động chạy toàn bộ EF Core Migrations, tạo bucket MinIO và khởi tạo công ty mặc định cùng tài khoản quản trị ban đầu.

### Địa chỉ truy cập & Tài khoản mặc định

| Dịch vụ | Địa chỉ | Ghi chú |
| :--- | :--- | :--- |
| **Giao diện Web (Frontend)** | `http://localhost:3000` | Cổng quản trị & nghiệp vụ kế toán (cổng duy nhất mở ra mạng LAN) |
| **Backend Health Check** | `http://localhost:5000/health` | Trả về `{"status":"healthy"}`; chỉ truy cập được trên chính máy chủ |
| **Swagger OpenAPI** | `http://localhost:5000/swagger` | Khả dụng khi đặt `ASPNETCORE_ENVIRONMENT=Development`; chỉ trên máy chủ |
| **MinIO Console** | `http://localhost:9001` | Đăng nhập theo `MINIO_ACCESS_KEY` / `MINIO_SECRET_KEY` trong `.env`; chỉ trên máy chủ |

> **Bảo mật triển khai (Issue #44):**
> - Backend (`5000`), PostgreSQL, MinIO (`9000`, `9001`) chỉ mở trên `INTERNAL_BIND_ADDRESS` (mặc định `127.0.0.1`), nên máy khác trong LAN chỉ vào được qua Nginx ở cổng `3000`. Cần quản trị từ xa thì dùng SSH tunnel, ví dụ `ssh -L 9001:127.0.0.1:9001 user@may-chu`.
> - Image MinIO và PostgreSQL được ghim theo digest, backend chạy bằng user không phải root (UID 1654), Nginx gửi kèm CSP và các security header.
> - **HTTPS:** Compose chỉ phục vụ HTTP. Nếu hệ thống truy cập được ngoài mạng nội bộ tin cậy, đặt một reverse proxy có chứng chỉ TLS (Nginx/Caddy) phía trước, trỏ về `127.0.0.1:3000` (đặt `FRONTEND_BIND_ADDRESS=127.0.0.1`) và giữ `AUTH_COOKIE_SECURE=true` (mặc định).
> - **Chỉ dùng HTTP nội bộ LAN** (`http://<IP-LAN>:3000`): đặt `AUTH_COOKIE_SECURE=false`, nếu không trình duyệt sẽ không lưu cookie refresh và phiên đăng nhập hết hạn sau 30 phút. Backend sẽ ghi cảnh báo khi khởi động để nhắc rằng cookie có thể đi qua HTTP không mã hóa.

- **Tài khoản quản trị khởi tạo mặc định** (cấu hình trong `.env.example` / `DbSeeder`):
  - Email: `admin@local.test`
  - Mật khẩu: `ChangeMe@123`

> **Giới hạn tải lên (Issue #43):** mỗi lần tải lên tối đa **60 MB** tổng dung lượng gửi đi (Nginx `client_max_body_size`, backend `[RequestSizeLimit]` và giao diện dùng chung một giá trị), tối đa `UPLOAD_MAX_BATCH_FILES` tệp và `UPLOAD_MAX_BATCH_UNCOMPRESSED_MB` sau giải nén cho cả lô. Trang **Tải lên** hiển thị các giới hạn đang áp dụng và chặn lô quá lớn ngay trước khi gửi; nếu vẫn vượt, hệ thống báo bằng tiếng Việt và gợi ý chia nhỏ lô. Mọi lỗi API đều hiển thị bằng tiếng Việt, mã lỗi chỉ hiện ở dòng phụ để hỗ trợ kỹ thuật tra cứu.
- Sau lần đăng nhập đầu tiên, vào mục **Quản trị hệ thống → Thông tin doanh nghiệp** để khai báo tên đơn vị, mã số thuế và đổi mật khẩu quản trị.

---

## Ảnh chụp màn hình (Screenshots)

> *(Khu vực dành sẵn để bổ sung ảnh chụp giao diện thực tế sau khi triển khai)*

| Màn hình | Ảnh minh họa |
| :--- | :--- |
| **Tổng quan & Báo cáo kỳ** | `<!-- ![Dashboard](docs/screenshots/dashboard.png) -->` |
| **Tải lên & Ghép cặp PDF ↔ XML** | `<!-- ![Upload](docs/screenshots/upload.png) -->` |
| **Chi tiết hóa đơn & Kết quả kiểm tra 5 lớp** | `<!-- ![Invoice Detail](docs/screenshots/invoice-detail.png) -->` |
| **Đối chiếu cuối kỳ với Tổng cục Thuế** | `<!-- ![Reconciliation](docs/screenshots/reconciliation.png) -->` |
| **Nhật ký hệ thống & Quản trị** | `<!-- ![Audit Logs](docs/screenshots/audit-logs.png) -->` |

---

## Kiểm thử tự động & Bảo mật

### Chạy kiểm thử tự động

**Unit Tests** (không cần Docker):
```bash
dotnet test backend/tests/EInvoiceAudit.UnitTests
```

**Integration Tests** chạy trên PostgreSQL và MinIO thật (không dùng Testcontainers), dùng cùng cơ sở dữ liệu cấu hình trong `.env`. Lệnh dưới đây dành cho Bash/Git Bash: nạp `POSTGRES_*`/`MINIO_*` từ `.env`, rồi trỏ tới cổng Docker mở ra máy host:
```bash
docker compose up -d postgres minio
set -a; . <(tr -d '\r' < .env); set +a
export POSTGRES_HOST=127.0.0.1 POSTGRES_PORT="${POSTGRES_HOST_PORT:-5432}" MINIO_ENDPOINT=127.0.0.1:9000
dotnet test backend/tests/EInvoiceAudit.IntegrationTests
```
- Dùng `127.0.0.1`, không dùng `localhost`. Từ Issue #44, Docker chỉ mở cổng PostgreSQL/MinIO trên IPv4 loopback. Trên Windows, `localhost` thử `::1` (IPv6) trước, nên mỗi kết nối mới bị chậm thêm vài giây; khi đó các test khởi tạo đồng thời vượt timeout 30 giây của Npgsql (`Timeout during reading attempt`).
- Khi PostgreSQL hoặc MinIO không kết nối được, toàn bộ Integration Tests được đánh dấu **Skipped** kèm lý do (`Integration infrastructure is not reachable: PostgreSQL at localhost:5432 ...`) thay vì FAIL hàng loạt bằng các assertion nghiệp vụ.
- Đặt `INTEGRATION_TESTS_REQUIRED=true` (CI luôn bật) để thiếu hạ tầng là **FAIL** thay vì Skip.
- Integration Tests không gọi VietQR thật (trỏ về cổng cục bộ đóng), nên chạy được hoàn toàn offline; MST người bán hư cấu dùng chung `099000000243` được gieo sẵn vào `partner_tax_cache` một lần và không bị lớp test nào xóa.
- Mỗi test tự tạo dữ liệu với khóa ngẫu nhiên nên chạy lặp lại được trên cùng cơ sở dữ liệu. Người dùng tạm của các bộ test phiên đăng nhập được xóa hẳn sau test; các bộ test nghiệp vụ xóa mềm dữ liệu của mình theo đúng quy tắc không xóa cứng.

**Frontend:**
```bash
npm --prefix frontend run typecheck   # tsc cho src/ và vite.config.ts (strict)
npm --prefix frontend run build
```

**CI** (`.github/workflows/ci.yml`, mỗi lần push lên `main` và mỗi Pull Request): khởi chạy `postgres` + `minio` bằng chính `docker-compose.yml`, build Release với `-warnaserror`, chạy Unit + Integration Tests (`INTEGRATION_TESTS_REQUIRED=true`), rồi `npm ci`, typecheck và build Frontend.

**Kết quả kiểm thử hiện tại:**
- **Backend:** `dotnet build` 0 cảnh báo / 0 lỗi; **Unit Tests 201 / 201 PASS**; **Integration Tests 37 / 37 PASS** (tổng **238**). Phạm vi chính:
  - Phân tích XML đa nhà cung cấp (`<HDon>` & `<TDiep><DLieu><HDon>`), `SignedXml` phát hiện sửa 1 byte, chống XML Signature Wrapping, bắt buộc chữ ký CQT với hóa đơn có mã, `SigningTime` phải nằm trong phần được ký.
  - `CA_CHAIN` fail-closed với các chế độ thu hồi `Online` / `Offline` / `NoCheck`; cảnh báo chứng thư sắp hết hạn có tính đến chứng thư đã gia hạn.
  - Ánh xạ CCCD 12 số ↔ MST 10 số; chặn **XXE / Billion Laughs**, **Zip Slip**, **Zip Bomb**, giả mạo Magic Bytes.
  - Công thức thuế GTGT, `TChat=2/3`, bảng tổng hợp `LTSuat`, quy đổi ngoại tệ `TGia`, đối chiếu PDF ↔ XML, cache VietQR 30 ngày.
  - Đối chiếu CQT (Excel & ZIP XML) theo trạng thái hủy/thay thế, ghép cặp theo chiều `INPUT`/`OUTPUT`.
  - Trên PostgreSQL thật: 0 khóa ngoại, 5 cột log, toàn vẹn tham chiếu ở tầng ứng dụng, Partial Unique Index, xóa mềm/khôi phục, lịch sử hậu kiểm theo lượt, luồng tải lên → xóa mềm → tải lại.
  - Phiên đăng nhập: xoay vòng refresh token với 25 luồng đồng thời, phát hiện dùng lại, khoảng ân hạn F5 (cùng IP/UA, ngoài cửa sổ, khác IP, khác UA, token đời cũ), thu hồi tức thì khi khóa/đổi vai trò, khóa đăng nhập sai, giới hạn tần suất, RBAC và che dữ liệu nhạy cảm.
- **Frontend:** `tsc --noEmit` 0 lỗi; `vite build` thành công. Các trang được tải theo nhu cầu (`React.lazy`), mã ứng dụng tách khỏi thư viện (`vendor-react`, `vendor-antd`, `vendor-charts`, `vendor-data`). Vite vẫn cảnh báo chunk `vendor-antd` (~1,1 MB, ~357 kB gzip) vượt 500 kB: đây là chính thư viện Ant Design, được trình duyệt lưu cache lâu dài, và cảnh báo được giữ nguyên có chủ đích để phát hiện nếu mã ứng dụng phình to.

### Nguyên tắc bảo mật & Dữ liệu riêng tư
- **Không commit dữ liệu thật và bí mật:** Các tệp/thư mục `.env`, `.env.local`, `sample-data/` (hóa đơn XML/PDF thật) và khóa bí mật chứng thư (`*.key`, `*.pem`, `*.pfx`, `*.p12`) đều đã được chặn trong `.gitignore`.
- **Chuẩn hóa xử lý lỗi (RFC 7807):** Toàn bộ lỗi `4xx`/`5xx` trả về định dạng `application/problem+json` có mã lỗi nghiệp vụ rõ ràng (kể cả `404` sai đường dẫn, `405` và `415` phát sinh trước khi vào Controller) và không rò rỉ stack trace ở môi trường Production.
- **Tối thiểu hóa dữ liệu ra ngoài:** Không gửi tệp hóa đơn, số tiền hay thông tin người mua tới bất kỳ dịch vụ bên thứ ba nào (VietQR chỉ nhận duy nhất chuỗi MST cần tra cứu).
