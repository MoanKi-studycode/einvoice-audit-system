# ARCHITECTURE.md — System Architecture, Data Model & API Spec

## 1. High-Level Data Flow

```mermaid
flowchart LR
    subgraph Client["Web Portal (React 18 + Ant Design v5)"]
        UI[Upload / Dashboard / Reconciliation UI]
    end

    subgraph API["ASP.NET Core 8 Web API (Clean Architecture)"]
        MW[JWT Auth + ProblemDetails Middleware]
        ING[Ingestion & Zip/MagicBytes Guard]
        XML[XmlAuditEngine: Parser + SignedXml + X509Chain + Math]
        PDF[PdfPig Extractor & Cross-Check]
        REC[GDT Reconciliation Engine]
        RPT[ClosedXML Report & Price Analytics]
    end

    subgraph Storage["Data & Storage Layer"]
        PG[(PostgreSQL 16)]
        MINIO[(MinIO Object Storage)]
        CA[Local /app/certs/vn-ca]
    end

    subgraph External["External Services"]
        VQR[VietQR Business API]
        OCSP[VN CA CRL/OCSP Servers]
    end

    UI -->|HTTPS REST + JWT + Multipart| MW
    MW --> ING
    ING -->|SHA-256 + Raw XML/PDF| MINIO
    ING --> XML
    ING --> PDF
    XML -->|CustomTrustStore| CA
    XML -->|Revocation Check| OCSP
    XML -->|Tax Code Only| VQR
    XML --> PG
    PDF --> PG
    REC --> PG
    RPT --> PG
    RPT -->|XLSX Stream| UI
```

## 2. Database Schema (PostgreSQL 16 DDL)

```sql
CREATE EXTENSION IF NOT EXISTS "pgcrypto";

CREATE TABLE companies (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(255) NOT NULL,
    tax_code VARCHAR(14) NOT NULL,
    legacy_tax_code VARCHAR(14),
    address TEXT,
    settings_json JSONB NOT NULL DEFAULT '{"roundingTolerance": 1, "priceSpikeThresholdPct": 15, "certExpiryAlertDays": [30, 14, 7]}'::jsonb,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE users (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    company_id UUID NOT NULL REFERENCES companies(id),
    email VARCHAR(255) NOT NULL UNIQUE,
    password_hash TEXT NOT NULL,
    full_name VARCHAR(150) NOT NULL,
    role VARCHAR(20) NOT NULL CHECK (role IN ('ADMIN', 'ACCOUNTANT', 'OWNER')),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE invoices (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    company_id UUID NOT NULL REFERENCES companies(id),
    direction VARCHAR(10) NOT NULL CHECK (direction IN ('INPUT', 'OUTPUT')),
    invoice_type VARCHAR(150),
    template_code VARCHAR(10) NOT NULL,         -- KHMSHDon (e.g., "1", "2")
    serial_code VARCHAR(20) NOT NULL,           -- KHHDon (e.g., "C26MYY")
    invoice_number VARCHAR(20) NOT NULL,        -- SHDon (e.g., "00000913")
    issue_date DATE NOT NULL,                   -- NLap
    signing_time TIMESTAMPTZ,                   -- SigningTime (UTC)
    mccqt VARCHAR(50),                          -- Mã CQT
    lookup_code VARCHAR(100),                   -- DLHDon/@Id or TransactionID
    seller_tax_code VARCHAR(14) NOT NULL,
    seller_name VARCHAR(255) NOT NULL,
    seller_address TEXT,
    seller_bank_account VARCHAR(50),
    buyer_tax_code VARCHAR(14),
    buyer_name VARCHAR(255),
    buyer_address TEXT,
    currency_code VARCHAR(10) NOT NULL DEFAULT 'VND',
    exchange_rate DECIMAL(18, 4) NOT NULL DEFAULT 1.0000,
    total_before_tax DECIMAL(18, 2) NOT NULL DEFAULT 0,
    total_discount DECIMAL(18, 2) NOT NULL DEFAULT 0,
    total_vat DECIMAL(18, 2) NOT NULL DEFAULT 0,
    total_amount DECIMAL(18, 2) NOT NULL DEFAULT 0,
    lifecycle_status VARCHAR(20) NOT NULL DEFAULT 'ORIGINAL'
        CHECK (lifecycle_status IN ('ORIGINAL', 'REPLACED', 'ADJUSTED', 'CANCELLED')),
    related_invoice_ref JSONB,                  -- TTHDLQuan parsed metadata
    audit_status VARCHAR(20) NOT NULL
        CHECK (audit_status IN ('VERIFIED', 'PENDING_XML', 'WARNING', 'INVALID', 'MANUAL_REVIEW')),
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    deleted_reason TEXT,
    deleted_by UUID REFERENCES users(id),
    deleted_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Strict Anti-Duplicate Constraint for Active Invoices
CREATE UNIQUE INDEX ux_invoices_unique_active
    ON invoices (company_id, seller_tax_code, template_code, serial_code, invoice_number)
    WHERE is_deleted = FALSE;

CREATE INDEX ix_invoices_company_date_status
    ON invoices (company_id, direction, issue_date DESC, audit_status)
    WHERE is_deleted = FALSE;

CREATE TABLE invoice_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    invoice_id UUID NOT NULL REFERENCES invoices(id) ON DELETE CASCADE,
    line_no INT NOT NULL,
    item_code VARCHAR(50),
    item_name VARCHAR(500) NOT NULL,
    unit VARCHAR(50),
    quantity DECIMAL(18, 6) NOT NULL DEFAULT 0,
    unit_price DECIMAL(18, 2) NOT NULL DEFAULT 0,
    discount_amount DECIMAL(18, 2) NOT NULL DEFAULT 0,
    vat_rate VARCHAR(20),                       -- e.g., "0%", "8%", "10%", "KCT", NULL
    vat_amount DECIMAL(18, 2) NOT NULL DEFAULT 0,
    line_total DECIMAL(18, 2) NOT NULL DEFAULT 0
);

CREATE INDEX ix_invoice_items_price_history
    ON invoice_items (item_name, invoice_id);

CREATE TABLE invoice_files (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    invoice_id UUID NOT NULL REFERENCES invoices(id) ON DELETE CASCADE,
    file_type VARCHAR(10) NOT NULL CHECK (file_type IN ('XML', 'PDF')),
    original_filename VARCHAR(255) NOT NULL,
    object_key VARCHAR(512) NOT NULL UNIQUE,
    sha256_hash CHAR(64) NOT NULL,
    file_size_bytes BIGINT NOT NULL,
    uploaded_by UUID NOT NULL REFERENCES users(id),
    uploaded_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX ix_invoice_files_sha256 ON invoice_files (sha256_hash);

CREATE TABLE audit_checks (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    invoice_id UUID NOT NULL REFERENCES invoices(id) ON DELETE CASCADE,
    check_code VARCHAR(30) NOT NULL CHECK (check_code IN (
        'SIGNATURE', 'SIGNING_TIME', 'CA_CHAIN', 'MATH', 'TAX_CODE', 'PDF_CROSSCHECK'
    )),
    status VARCHAR(25) NOT NULL CHECK (status IN (
        'PASS', 'WARNING', 'FAIL', 'UNVERIFIED_EXTERNAL'
    )),
    message TEXT NOT NULL,
    details_json JSONB,
    checked_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE partner_tax_cache (
    tax_code VARCHAR(14) PRIMARY KEY,
    legal_name VARCHAR(255),
    address TEXT,
    raw_response_json JSONB,
    fetched_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE reconciliation_sessions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    company_id UUID NOT NULL REFERENCES companies(id),
    source_format VARCHAR(20) NOT NULL CHECK (source_format IN ('GDT_EXCEL', 'GDT_ZIP_XML')),
    direction VARCHAR(10) NOT NULL CHECK (direction IN ('INPUT', 'OUTPUT')),
    period_from DATE NOT NULL,
    period_to DATE NOT NULL,
    summary_json JSONB NOT NULL,                -- matchedCount, missingInInternal, missingOrMismatchInGdt
    details_json JSONB NOT NULL,
    created_by UUID NOT NULL REFERENCES users(id),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE audit_logs (
    id BIGSERIAL PRIMARY KEY,
    company_id UUID NOT NULL,
    user_id UUID,
    action VARCHAR(50) NOT NULL,                -- UPLOAD, VERIFY, SOFT_DELETE, DOWNLOAD, CONFIG_UPDATE, LOGIN
    entity_type VARCHAR(50) NOT NULL,
    entity_id VARCHAR(100),
    payload_json JSONB,
    ip_address VARCHAR(45),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX ix_audit_logs_company_time ON audit_logs (company_id, created_at DESC);
```

## 3. Environment Configuration (`.env.example`)

```env
POSTGRES_HOST=postgres
POSTGRES_PORT=5432
POSTGRES_DB=einvoice_audit
POSTGRES_USER=einvoice_user
POSTGRES_PASSWORD=change_me_strong_password

MINIO_ENDPOINT=minio:9000
MINIO_ACCESS_KEY=minioadmin
MINIO_SECRET_KEY=change_me_minio_secret
MINIO_BUCKET=einvoice-files
MINIO_USE_SSL=false

JWT_SECRET=change_me_min_32_chars_secret_key
JWT_ISSUER=EInvoiceAuditApi
JWT_AUDIENCE=EInvoiceAuditWeb
JWT_ACCESS_TOKEN_MINUTES=30
JWT_REFRESH_TOKEN_DAYS=7

SEED_ADMIN_EMAIL=admin@local.test
SEED_ADMIN_PASSWORD=ChangeMe@123

VIETQR_API_BASE_URL=https://api.vietqr.io/v2/business
VIETQR_TIMEOUT_SECONDS=5

VN_CA_CERTS_PATH=/app/certs/vn-ca
UPLOAD_MAX_FILE_MB=10
UPLOAD_MAX_ZIP_UNCOMPRESSED_MB=50
UPLOAD_MAX_ZIP_ENTRIES=200
```

## 4. API Endpoints Specification (`/api/v1`)

### 4.1 Auth

| Method | Route | Request | Response (`200 OK`) | Errors |
| :--- | :--- | :--- | :--- | :--- |
| `POST` | `/api/v1/auth/login` | `{ "email": "...", "password": "..." }` | `{ "accessToken": "...", "expiresIn": 1800, "user": { "id", "fullName", "role" } }` + `Set-Cookie: refreshToken` (`HttpOnly; Secure; SameSite=Strict`) | `401` Invalid credentials |
| `POST` | `/api/v1/auth/refresh` | Cookie `refreshToken` | `{ "accessToken": "...", "expiresIn": 1800 }` | `401` Expired/Revoked |
| `POST` | `/api/v1/auth/logout` | Cookie `refreshToken` | `204 No Content` | — |

### 4.2 Ingestion & Invoice Management

| Method | Route | Request | Response | Errors |
| :--- | :--- | :--- | :--- | :--- |
| `POST` | `/api/v1/invoices/upload` | `multipart/form-data`: `files[]` (`.xml`, `.pdf`, `.zip`), `direction` (`INPUT`/`OUTPUT`) | `200 OK` Batch result summary (see JSON sample below) | `400` Invalid Magic Bytes / Zip Slip / Size limit |
| `GET` | `/api/v1/invoices` | Query: `direction`, `status`, `fromDate`, `toDate`, `search`, `page`, `pageSize` | `200 OK` `{ "items": [...], "totalCount": 42, "totalAmountSum": 15400000 }` | `401`, `403` |
| `GET` | `/api/v1/invoices/{id}` | Path: `id` (UUID) | `200 OK` Full invoice + `items[]` + `files[]` + `auditChecks[]` | `404` |
| `POST` | `/api/v1/invoices/{id}/attach-xml` | `multipart/form-data`: `file` (`.xml`) | `200 OK` Updated invoice + re-run audit results | `400` Key mismatch, `404` |
| `PATCH` | `/api/v1/invoices/{id}/manual-key` | `{ "sellerTaxCode", "templateCode", "serialCode", "invoiceNumber", "issueDate", "totalAmount" }` | `200 OK` Updates `MANUAL_REVIEW` record & attempts auto-pair | `400`, `409` Duplicate |
| `POST` | `/api/v1/invoices/{id}/retry-checks` | Empty body | `200 OK` Re-runs `UNVERIFIED_EXTERNAL` checks (VietQR / CA) | `404` |
| `DELETE` | `/api/v1/invoices/{id}` | `{ "reason": "Hóa đơn nhập nhầm kỳ" }` | `200 OK` Soft-deletes (`is_deleted=true`) + writes `audit_logs` | `400` Missing reason, `403` |
| `GET` | `/api/v1/invoices/{id}/files/{fileId}/download` | Auth JWT required | `200 OK` Binary stream (`application/xml` or `application/pdf`) | `403`, `404` |
| `POST` | `/api/v1/invoices/export-zip` | `{ "invoiceIds": ["uuid1", "uuid2"] }` | `200 OK` `application/zip` structured as `YYYY/MM/{SellerTaxCode}/` | `400` |

**Sample Response — `POST /api/v1/invoices/upload`:**
```json
{
  "totalFilesReceived": 4,
  "processed": [
    {
      "filename": "2C26MYY_00000913.xml",
      "outcome": "CREATED_OR_PAIRED",
      "invoiceId": "8f2a9c10-...",
      "auditStatus": "VERIFIED",
      "warnings": ["MST_12_TO_10_MAPPED: 056169000243 -> 4201400541 (CN matched)"]
    },
    {
      "filename": "2C26MYY_00000913.pdf",
      "outcome": "PAIRED_WITH_XML",
      "invoiceId": "8f2a9c10-...",
      "auditStatus": "VERIFIED",
      "warnings": []
    }
  ],
  "skippedDuplicates": [],
  "rejected": []
}
```

### 4.3 Reconciliation, Reports & Admin

| Method | Route | Request | Response |
| :--- | :--- | :--- | :--- |
| `POST` | `/api/v1/reconciliation/run` | `multipart/form-data`: `file` (GDT `.xlsx` or `.zip`), `direction`, `periodFrom`, `periodTo` | `200 OK` `{ "sessionId", "matched": [...], "missingInInternal": [...], "missingOrMismatchInGdt": [...] }` |
| `GET` | `/api/v1/reports/summary` | Query: `direction`, `fromDate`, `toDate` | `200 OK` Totals by status, monthly trend, top partners, `priceAnomalies[]`, `expiringCertAlerts[]` |
| `GET` | `/api/v1/reports/export-excel` | Query: `direction`, `fromDate`, `toDate`, `onlyVerified=true` | `200 OK` `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet` |
| `GET/PUT` | `/api/v1/admin/company` | Company profile + `settingsJson` | `200 OK` (`ADMIN` only) |
| `GET/POST/PATCH` | `/api/v1/admin/users` | User CRUD + Role assignment | `200 OK` (`ADMIN` only) |
| `GET` | `/api/v1/admin/audit-logs` | Query: `action`, `userId`, `fromDate`, `toDate`, `page` | `200 OK` Paginated immutable logs (`ADMIN` only) |
