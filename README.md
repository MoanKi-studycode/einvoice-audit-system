# E-Invoice Audit & Reconciliation System

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![React 18](https://img.shields.io/badge/React-18.3-61DAFB?logo=react&logoColor=black)](https://react.dev/)
[![TypeScript](https://img.shields.io/badge/TypeScript-5.6-3178C6?logo=typescript&logoColor=white)](https://www.typescriptlang.org/)
[![PostgreSQL 16](https://img.shields.io/badge/PostgreSQL-16-4169E1?logo=postgresql&logoColor=white)](https://www.postgresql.org/)
[![MinIO](https://img.shields.io/badge/MinIO-S3%20Storage-C72E49?logo=minio&logoColor=white)](https://min.io/)
[![Docker Compose](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)](https://docs.docker.com/compose/)

> **Hệ thống Kiểm tra, Xác thực Chữ ký số, Đối chiếu PDF ↔ XML & Lưu trữ Hóa đơn Điện tử** theo quy chuẩn Việt Nam (**Nghị định 123/2020/NĐ-CP**, **Thông tư 78/2021/TT-BTC**, Quyết định 1450/QĐ-TCT & 1510/QĐ-TCT).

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
  - Chống **Zip Slip** (chặn đường dẫn chứa `..` hoặc thoát thư mục đích) và **Zip Bomb** (giới hạn mặc định `10 MB/tệp`, `50 MB` giải nén/ZIP và tối đa `200` tệp/ZIP trong quá trình đọc stream).
  - Chống **XXE & XML Bomb** (`DtdProcessing.Prohibit`, `XmlResolver = null`, `MaxCharactersInDocument = 10_000_000`).
- **Hỗ trợ đa nhà cung cấp hóa đơn Việt Nam** (MISA, VNPT, Viettel, EVN...): tự động nhận diện cả cấu trúc `<HDon>` trực tiếp, `<TDiep><DLieu><HDon>`, cũng như hóa đơn khởi tạo từ máy tính tiền (`KHMSHDon = 2` hoặc `MCCQT` bắt đầu bằng `M2-`).
- **Tự động ghép cặp PDF ↔ XML** theo khóa nghiệp vụ `(seller_tax_code, template_code, serial_code, invoice_number)` hoặc mã tra cứu (`DLHDon/@Id`):
  - Chỉ tải lên PDF → tạo bản ghi trạng thái `PENDING_XML` kèm gợi ý tải XML gốc để bổ sung sau.
  - PDF dạng ảnh/scan không đọc được văn bản → chuyển sang `MANUAL_REVIEW` cho phép kế toán nhập khóa thủ công và tự động ghép cặp khi có XML.

### 2. Quy trình kiểm tra 5 lớp & Đối chiếu PDF ↔ XML
Mỗi tệp XML hợp lệ được đi qua 5 bước kiểm tra độc lập kèm bước đối chiếu bản hiển thị PDF:
1. **Chữ ký số người bán (`SIGNATURE`):** Xác thực toàn vẹn toán học bằng `.NET Native Cryptography` (`SignedXml.CheckSignature` với `PreserveWhitespace = true` để bảo toàn chuẩn hóa C14N); xác thực thêm chữ ký `<CQT>` nếu có và không báo lỗi giả đối với hóa đơn máy tính tiền. Hỗ trợ ánh xạ CCCD 12 số của hộ kinh doanh với MST 10 số cũ trên chứng thư số (`MST_12_TO_10_MAPPED`).
2. **Thời điểm ký số (`SIGNING_TIME`):** Đọc `<SigningTime>` không phụ thuộc namespace (`LocalName == "SigningTime"` để xử lý tình huống reset `xmlns=""` trong XML nhà cung cấp Việt Nam), đối chiếu hiệu lực `NotBefore ≤ SigningTime ≤ NotAfter` và tính hợp lý so với ngày lập hóa đơn (`NLap`).
3. **Chuỗi chứng thư số CA Việt Nam (`CA_CHAIN`):** Kiểm tra `X509Chain` theo chế độ `X509ChainTrustMode.CustomRootTrust` sử dụng kho chứng thư công khai tại `certs/vn-ca/` tại đúng thời điểm ký (`VerificationTime = SigningTime`). Khi thiếu chứng thư CA nội bộ hoặc máy chủ OCSP/CRL ngoại tuyến, hệ thống ghi nhận `WARNING` (`CA_UNVERIFIED_OFFLINE`) thay vì báo sai lệch chữ ký.
4. **Công thức kế toán & Thuế GTGT (`MATH`):** Sử dụng hoàn toàn kiểu `decimal` (`DECIMAL(18,2)` cho tiền tệ, `DECIMAL(18,6)` cho số lượng), kiểm tra thành tiền từng dòng, tổng chiết khấu, tổng thuế GTGT, tổng thanh toán theo sai số làm tròn cấu hình được; kiểm tra MST người mua đối với hóa đơn đầu vào; tự động liên kết và cập nhật trạng thái hóa đơn gốc (`REPLACED` / `ADJUSTED`) khi phát hiện thẻ `<TTHDLQuan>`.
5. **Tra cứu trạng thái MST đối tác (`TAX_CODE`):** Tích hợp VietQR Business API theo nguyên tắc tối thiểu hóa dữ liệu (chỉ gửi duy nhất chuỗi MST, không gửi nội dung hay giá trị hóa đơn), có bộ nhớ đệm `partner_tax_cache` 30 ngày, timeout 5 giây và nút thử lại (`retry-checks`) khi dịch vụ ngoài gián đoạn.
6. **Đối chiếu nội dung PDF ↔ XML (`PDF_CROSSCHECK`):** Trích xuất văn bản PDF bằng `UglyToad.PdfPig` + Regex, so sánh MST người bán, ký hiệu, số hóa đơn và tổng tiền thanh toán với XML gốc; mọi sai lệch số tiền hoặc số hóa đơn lập tức cảnh báo đỏ `INVALID`.

### 3. Đối chiếu CQT cuối kỳ, Báo cáo & Xuất dữ liệu
- **Đối chiếu cuối kỳ với Tổng cục Thuế:** Tiếp nhận cả bảng kê Excel (`.xlsx` đọc qua `ClosedXML`) và gói `.zip` chứa XML xuất từ `hoadondientu.gdt.gov.vn`, phân tách thành 3 nhóm trực quan: **Khớp hoàn toàn**, **Thiếu trong hệ thống**, **Lệch số tiền / Thiếu trên CQT** và lưu lịch sử từng phiên.
- **Dashboard phân tích & Cảnh báo sớm:** Biểu đồ xu hướng giá trị hóa đơn theo tháng (loại trừ hóa đơn đã xóa, bị thay thế, đã hủy), top đối tác, cảnh báo **biến động đơn giá bất thường** vượt ngưỡng cấu hình (mặc định `15%`), và cảnh báo **chứng thư số đầu ra sắp hết hạn** (`30 / 14 / 7` ngày).
- **Xuất bảng kê & Lưu trữ:** Xuất bảng kê kế toán chuẩn Excel (`.xlsx`) có tùy chọn lọc chỉ các hóa đơn đã xác thực (`onlyVerified`), và xuất gói `.zip` hóa đơn được phân thư mục tự động theo `YYYY/MM/{SellerTaxCode}/`.

### 4. Xóa mềm bất biến, Phân quyền & Nhật ký hệ thống
- **Không xóa cứng (Immutable Archival):** Mọi thao tác xóa hóa đơn đều là xóa mềm (`is_deleted = true`, bắt buộc nhập lý do `deleted_reason`, lưu người xóa và thời điểm xóa) và không bao giờ xóa tệp gốc trong MinIO.
- **Cho phép tải lên lại sau khi xóa mềm:** Bảng `invoices` áp dụng PostgreSQL Partial Unique Index `ux_invoices_unique_active` (`WHERE is_deleted = false`), kết hợp lưu trữ định danh theo nội dung trên MinIO (`{companyId}/{yyyy}/{MM}/{sha256}.{ext}`) và chỉ mục duy nhất theo cặp `(invoice_id, object_key)` trên `invoice_files` — đảm bảo kế toán có thể xóa hóa đơn tải nhầm chiều Đầu vào rồi tải lên lại đúng cặp XML/PDF đó sang Đầu ra mà vẫn giữ nguyên dấu vết lịch sử cũ.
- **Phân quyền RBAC & Bảo vệ dữ liệu cá nhân:** 3 vai trò `ADMIN`, `ACCOUNTANT`, `OWNER` (chỉ xem báo cáo, hóa đơn và kết quả các phiên đối chiếu CQT; giao diện ẩn mọi thao tác không thuộc quyền; hỗ trợ che CCCD 12 số và số tài khoản ngân hàng qua `DataMaskingService`); xác thực JWT Access Token + HttpOnly Refresh Token Cookie.
- **Nhật ký hệ thống (`audit_logs`):** Lưu vết chỉ ghi thêm (append-only) toàn bộ sự kiện đăng nhập, tải lên, xác minh, xóa hóa đơn, tải tệp, đối chiếu CQT, thay đổi cấu hình và cảnh báo tệp không an toàn.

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
    end

    subgraph External["External Verification"]
        VQR["VietQR Business API (Tax Code Only)"]
    end

    UI -->|"HTTPS REST + JWT + Multipart"| MW
    MW --> ING
    ING -->|"Content-Addressed SHA-256"| MINIO
    ING --> XML
    ING --> PDF
    XML -->|"CustomRootTrust"| CA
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
├── docker-compose.yml                      # Khởi chạy trọn bộ PostgreSQL, MinIO, Backend, Frontend
├── .env.example                            # Mẫu biến môi trường (không chứa bí mật thật)
├── certs/
│   └── vn-ca/                              # Kho chứng thư công khai Root/Intermediate CA Việt Nam (.cer/.crt)
├── backend/
│   ├── EInvoiceAudit.sln
│   ├── Dockerfile
│   ├── src/
│   │   ├── EInvoiceAudit.Domain/           # Entities, Enums, ValueObjects (InvoiceKey), Exceptions (0 NuGet deps)
│   │   ├── EInvoiceAudit.Application/      # Interfaces, DTOs, Validators, Features (Upload, Invoices, Reconciliation, Reports, Admin, Auth)
│   │   ├── EInvoiceAudit.Infrastructure/   # AppDbContext, EF Configurations, Migrations, MinIO, XmlAudit, PdfPig, ClosedXML, VietQR, Security
│   │   └── EInvoiceAudit.Api/              # Thin Controllers, GlobalExceptionMiddleware (RFC 7807), StartupInitializationService
│   └── tests/
│       ├── EInvoiceAudit.UnitTests/        # 60 Unit Tests (XML parser, SignedXml tamper, Math, XXE/ZipSlip, PdfPig, VietQR, MinIO)
│       └── EInvoiceAudit.IntegrationTests/ # 13 Integration Tests (API E2E, RBAC, Partial Unique Index, Soft-delete re-upload, Reconciliation, Reports)
└── frontend/
    ├── Dockerfile
    ├── nginx.conf
    ├── package.json
    └── src/
        ├── api/                            # Axios client (JWT + auto-refresh) & endpoint modules
        ├── components/                     # AppLayout, ProtectedRoute, StatusBadge, MaskedField
        ├── context/                        # AuthContext
        ├── features/                       # auth/, upload/, invoices/, reconciliation/, reports/, admin/
        ├── types/                          # TypeScript DTO contracts
        └── utils/                          # Định dạng tiền tệ, ngày giờ Việt Nam, tải tệp
```

---

## Hướng dẫn khởi chạy nhanh (Quick Start)

### Yêu cầu môi trường
- **Docker** và **Docker Compose** (khuyên dùng để khởi chạy toàn bộ hệ thống chỉ với một lệnh).
- *(Tùy chọn, để chạy test hoặc phát triển cục bộ)* **.NET 8 SDK** và **Node.js 20+**.

### Bước 1: Tạo tệp cấu hình môi trường
```bash
cp .env.example .env
```
*(Trên Windows PowerShell: `Copy-Item .env.example .env`)*

> **Lưu ý:** Khi triển khai ngoài môi trường phát triển cục bộ, hãy đổi ngay `POSTGRES_PASSWORD`, `MINIO_SECRET_KEY`, `JWT_SECRET` (tối thiểu 32 ký tự) và `SEED_ADMIN_PASSWORD` trong `.env`.

### Bước 2 (Tùy chọn): Nạp chứng thư số CA Việt Nam
Đặt các tệp chứng thư công khai Root CA và Intermediate CA (`.cer` hoặc `.crt`) của NEAC / MISA-CA / VNPT-CA / Viettel-CA... vào thư mục `certs/vn-ca/`. Xem chi tiết tại [certs/vn-ca/README.md](certs/vn-ca/README.md).
- Nếu bỏ qua bước này, hệ thống vẫn xác thực toàn vẹn chữ ký `SignedXml` bình thường và hiển thị cảnh báo mềm ở bước chuỗi chứng thư (`CA_UNVERIFIED_OFFLINE`).

### Bước 3: Build và khởi chạy bằng Docker Compose
```bash
docker compose up -d --build
```

Khi khởi động, dịch vụ `backend` (`StartupInitializationService`) sẽ tự động chạy toàn bộ EF Core Migrations, tạo bucket MinIO và khởi tạo công ty mặc định cùng tài khoản quản trị ban đầu.

### Địa chỉ truy cập & Tài khoản mặc định

| Dịch vụ | Địa chỉ | Ghi chú |
| :--- | :--- | :--- |
| **Giao diện Web (Frontend)** | `http://localhost:3000` | Cổng quản trị & nghiệp vụ kế toán |
| **Backend Health Check** | `http://localhost:5000/health` | Trả về `{"status":"healthy"}` |
| **Swagger OpenAPI** | `http://localhost:5000/swagger` | Khả dụng khi đặt `ASPNETCORE_ENVIRONMENT=Development` |
| **MinIO Console** | `http://localhost:9001` | Đăng nhập theo `MINIO_ACCESS_KEY` / `MINIO_SECRET_KEY` trong `.env` |

- **Tài khoản quản trị khởi tạo mặc định** (cấu hình trong `.env.example` / `DbSeeder`):
  - Email: `admin@local.test`
  - Mật khẩu: `ChangeMe@123`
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
Đảm bảo container `postgres` và `minio` đang chạy (`docker compose up -d postgres minio`) trước khi chạy Integration Tests:

```bash
# Backend: Unit Tests (60 tests) + Integration Tests (13 tests)
dotnet test backend/EInvoiceAudit.sln

# Frontend: Kiểm tra kiểu TypeScript nghiêm ngặt & build production
npm --prefix frontend run typecheck
npm --prefix frontend run build
```

**Kết quả kiểm thử hiện tại:**
- **Backend (`dotnet test`):** **73 / 73 PASS** (`60` Unit Tests + `13` Integration Tests, 0 lỗi, 0 cảnh báo), bao phủ:
  - Phân tích XML đa nhà cung cấp (`<HDon>` & `<TDiep><DLieu><HDon>`), xác thực chữ ký `SignedXml` và phát hiện sửa đổi chỉ 1 byte trong nội dung hóa đơn.
  - Ánh xạ hộ kinh doanh CCCD 12 số ↔ MST 10 số trên chứng thư số.
  - Chặn tấn công **XXE / Billion Laughs**, **Zip Slip**, **Zip Bomb** và giả mạo Magic Bytes.
  - Sai lệch công thức thuế GTGT, sai lệch đối chiếu PDF ↔ XML, cache VietQR 30 ngày và dự phòng khi API ngoài lỗi.
  - Luồng API đầy đủ: tải lên → xóa mềm → tải lên lại đúng cặp XML/PDF sang chiều mới đạt `VERIFIED`, đối chiếu CQT (Excel & ZIP XML), báo cáo cảnh báo biến động giá / chứng thư sắp hết hạn, phân quyền RBAC và che thông tin nhạy cảm.
- **Frontend (`tsc --noEmit` & `vite build`):** **0 lỗi**.

### Nguyên tắc bảo mật & Dữ liệu riêng tư
- **Không commit dữ liệu thật và bí mật:** Các tệp/thư mục `.env`, `.env.local`, `sample-data/` (hóa đơn XML/PDF thật) và khóa bí mật chứng thư (`*.key`, `*.pem`, `*.pfx`, `*.p12`) đều đã được chặn trong `.gitignore`.
- **Chuẩn hóa xử lý lỗi (RFC 7807):** Toàn bộ lỗi `4xx`/`5xx` trả về định dạng `application/problem+json` có mã lỗi nghiệp vụ rõ ràng và không rò rỉ stack trace ở môi trường Production.
- **Tối thiểu hóa dữ liệu ra ngoài:** Không gửi tệp hóa đơn, số tiền hay thông tin người mua tới bất kỳ dịch vụ bên thứ ba nào (VietQR chỉ nhận duy nhất chuỗi MST cần tra cứu).
