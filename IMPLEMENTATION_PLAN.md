# IMPLEMENTATION_PLAN.md — Step-by-Step Execution Checklist

> Execute sequentially. Check off `[x]` only after build passes (`dotnet build` / `tsc --noEmit`) and automated tests pass (`dotnet test`).

## Phase 1: Workspace, Docker & Solution Bootstrap
- [x] Initialize Git monorepo structure (`backend/`, `frontend/`, `certs/vn-ca/`, `.env.example`, `.gitignore`).
- [x] Create `docker-compose.yml` with services: `postgres` (PostgreSQL 16), `minio` (with bucket auto-init), `backend`, `frontend`.
- [x] Scaffold .NET 8 Clean Architecture solution (`EInvoiceAudit.Domain`, `EInvoiceAudit.Application`, `EInvoiceAudit.Infrastructure`, `EInvoiceAudit.Api`, `EInvoiceAudit.UnitTests`, `EInvoiceAudit.IntegrationTests`).
- [x] Install locked NuGet packages (`Npgsql.EntityFrameworkCore.PostgreSQL`, `System.Security.Cryptography.Xml`, `Minio`, `UglyToad.PdfPig`, `ClosedXML`, `FluentValidation.AspNetCore`, `JwtBearer`, `xUnit`, `FluentAssertions`).
- [x] Scaffold React 18 + TypeScript + Vite + Ant Design v5 + TanStack Query + Axios + Recharts in `frontend/` with `strict: true`.
- [x] Add `certs/vn-ca/README.md` documenting how to drop Vietnamese Root/Intermediate CA `.cer` files into the trust directory.

## Phase 2: Database Layer, Auth & Security Core
- [x] Implement Domain Entities, Enums, `InvoiceKey`, and custom Domain Exceptions in `EInvoiceAudit.Domain`.
- [x] Implement `AppDbContext` and EF Core `IEntityTypeConfiguration` classes in `Infrastructure/Persistence` matching exact SQL schema in `ARCHITECTURE.md` (including `ux_invoices_unique_active` partial unique index and `JSONB` columns).
- [x] Generate initial EF Core migration and verify `dotnet ef database update` against Docker PostgreSQL 16.
- [x] Implement `DbSeeder` (default `Company` record + `SEED_ADMIN_EMAIL` / `SEED_ADMIN_PASSWORD`).
- [x] Implement `JwtTokenService` (Access Token + HttpOnly Refresh Token cookie), `PasswordHasher`, `AuthController`, and RBAC authorization policies (`ADMIN`, `ACCOUNTANT`, `OWNER`).
- [x] Implement `GlobalExceptionMiddleware` returning RFC 7807 `ProblemDetails` and `AuditLogService` (append-only).
- [x] Implement `MinioFileStorageService` with `SHA-256` hashing and authenticated stream download.

## Phase 3: Core XML Audit Engine & PDF Cross-Check (Highest Priority)
- [x] Implement `FileSecurityGuard` (Magic Bytes validation, ZIP Bomb size/entry limits, Zip Slip path traversal check).
- [x] Implement `XmlInvoiceParser` with `XmlResolver = null` & `DtdProcessing.Prohibit`, supporting both direct `<HDon>` and `<TDiep><DLieu><HDon>`, extracting `TTChung`, `NBan`, `NMua`, `DSHHDVu`, `TToan`, `MCCQT`, `TTHDLQuan`.
- [x] Implement `XmlSignatureVerifier`:
  - [x] Load XML with `PreserveWhitespace = true` and verify `<NBan>` (and `<CQT>` if non-cash-register) via `SignedXml.CheckSignature()`.
  - [x] Extract `SigningTime` using `LocalName == "SigningTime"` (namespace-safe).
  - [x] Verify `cert.NotBefore <= SigningTime <= cert.NotAfter` and `CN` / `MST` matching (including 12-digit CCCD ↔ 10-digit legacy MST mapping rule).
  - [x] Verify `X509Chain` with `CustomRootTrust` from `VN_CA_CERTS_PATH` and graceful `WARNING` (`CA_UNVERIFIED_OFFLINE`) fallback.
- [x] Implement `MathRuleEngine` (line-item math, VAT/total check with configurable rounding tolerance, buyer tax code check, replacement/adjustment `<TTHDLQuan>` lifecycle update).
- [x] Implement `VietQrTaxCodeClient` with 30-day `partner_tax_cache`, 5s timeout, tax-code-only payload, and `UNVERIFIED_EXTERNAL` fallback.
- [x] Implement `PdfPigInvoiceExtractor` + Regex parser + `PdfXmlCrossChecker` (with `MANUAL_REVIEW` fallback for scanned PDFs).
- [x] Write Unit Tests in `EInvoiceAudit.UnitTests` covering:
  - [x] Real MISA cash-register XML parsing & valid `SignedXml` verification.
  - [x] Tampered XML test (modify 1 digit in `<TgTTTBSo>` → MUST return `SIGNATURE` = `FAIL`).
  - [x] 12-digit CCCD vs 10-digit Cert MST mapping test.
  - [x] XXE payload injection test & Zip Slip path traversal test (MUST reject).
  - [x] Math discrepancy & PDF↔XML amount mismatch tests.

## Phase 4: Ingestion, Reconciliation & Reporting APIs
- [x] Implement `POST /api/v1/invoices/upload` (single/batch `.xml`, `.pdf`, `.zip`, SHA-256 idempotency, automatic PDF↔XML pairing).
- [x] Implement Invoice CRUD endpoints (`GET /invoices`, `GET /invoices/{id}`, `POST /attach-xml`, `PATCH /manual-key`, `POST /retry-checks`, `DELETE` soft-delete, `GET /files/{fileId}/download`, `POST /export-zip`).
- [x] Implement `GdtExcelParser` (`ClosedXML`) and `GdtZipXmlParser` + `POST /api/v1/reconciliation/run` returning 3 reconciliation buckets.
- [x] Implement `GET /api/v1/reports/summary` (period totals excluding `REPLACED`/`CANCELLED`/`is_deleted`, price spike detection, certificate expiry alerts) and `GET /api/v1/reports/export-excel`.
- [x] Implement Admin endpoints (`/admin/company`, `/admin/users`, `/admin/audit-logs`) + `DataMaskingService`.
- [x] Run `dotnet test` (unit + integration tests) and verify Swagger OpenAPI spec at `/swagger`.

## Phase 5: Frontend Web Portal (React 18 + Ant Design v5)
- [x] Setup Axios client (`api/client.ts`) with JWT Bearer injection, automatic `401` refresh retry, and global Ant Design `notification` error handler for `ProblemDetails`.
- [x] Build `LoginPage` and protected `AppLayout` (Sidebar navigation scoped by user role).
- [x] Build `UploadDropzonePage` (Ant Design `Upload.Dragger` supporting `.xml/.pdf/.zip`, direction selector `INPUT`/`OUTPUT`, batch result summary table).
- [x] Build `InvoiceListPage` (filters by direction, status badges, date range, search; bulk ZIP download; soft-delete modal with mandatory reason).
- [x] Build `InvoiceDetailPage` (invoice header & line items table, 5-layer audit check cards with Retry button for `UNVERIFIED_EXTERNAL`, inline XML attachment for `PENDING_XML`, manual key form for `MANUAL_REVIEW`, authenticated PDF/XML download).
- [x] Build `ReconciliationPage` (upload GDT `.xlsx` or `.zip`, 3 tabbed result tables: Matched / Missing Internal / Mismatch GDT).
- [x] Build `DashboardReportPage` (KPI cards, Recharts monthly chart, certificate expiry banner, price spike table, Export Excel button).
- [x] Build Admin pages (`CompanySettingsPage`, `UsersPage`, `AuditLogsPage`).
- [x] Run `npm run typecheck` and `npm run build` with zero errors.

## Phase 6: End-to-End Verification & Packaging
- [x] Run full stack via `docker compose up --build`.
- [x] Execute E2E smoke test using real family household business invoices (`2C26MYY_00000913/914/915` XML + PDF) + tampered copy test (edit PDF/XML amount → verify red `INVALID` alert) + Excel export verification.
- [x] Verify `audit_logs` records all actions and confirm no hard-delete path exists.
