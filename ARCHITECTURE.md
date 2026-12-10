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

### 2.1 Schema Conventions (Issues #12, #13, #14)

* **No physical foreign keys.** The database contains zero `FOREIGN KEY` constraints and no `ON DELETE CASCADE`. `SELECT conname FROM pg_constraint WHERE contype = 'f'` must return 0 rows.
  * Relationships are still modelled in EF Core (navigations, `DeleteBehavior.ClientNoAction`) so queries can `Include` them, but `NoPhysicalForeignKeyMigrationsSqlGenerator` (registered via `ReplaceService<IMigrationsSqlGenerator, ...>`) strips every `CREATE TABLE ... FOREIGN KEY`/`ADD CONSTRAINT ... FOREIGN KEY` from future migrations.
  * Referential integrity is enforced in the application: `ApplicationReferentialIntegrityInterceptor` checks every added row, and every row whose foreign key value changed, before `SaveChanges`. The referenced parent must be tracked in the same unit of work or exist in the database with `deleted = false`. Otherwise `ReferentialIntegrityException` (`409 REFERENCED_RECORD_NOT_FOUND`) is raised and nothing is written.
  * Multi-step write workflows (upload, attach-xml, manual-key auto-pair, retry-checks, soft delete, restore) run inside `IAppDbContext.ExecuteInTransactionAsync`, which wraps the execution strategy and an explicit database transaction, so parent checks, superseding and audit-log writes commit or roll back together.
* **Five operation-log columns** on every business table (`companies`, `users`, `invoices`, `invoice_items`, `invoice_files`, `audit_checks`, `partner_tax_cache`, `reconciliation_sessions`):

  | Column | Type | Rule |
  | :--- | :--- | :--- |
  | `deleted` | `BOOLEAN NOT NULL DEFAULT FALSE` | Soft-delete flag |
  | `created_date` | `TIMESTAMPTZ NOT NULL DEFAULT NOW()` | Set on insert, immutable afterwards |
  | `created_user` | `UUID NULL` | `sub` claim of the JWT on insert; `NULL` for system jobs and seeding |
  | `updated_date` | `TIMESTAMPTZ NULL` | Set on every update (including soft delete) |
  | `updated_user` | `UUID NULL` | `sub` claim of the JWT on every update |

  The values are assigned only by `AuditableEntitySaveChangesInterceptor` from `ICurrentUser` (JWT claims) and `TimeProvider`. Values sent by clients or set by services are overwritten, and `created_*` columns are never modified after insert.
* **Soft delete only.** The same interceptor turns every EF Core `Remove` of an auditable entity into `deleted = true` plus `updated_date`/`updated_user`. A global query filter `WHERE deleted = false` is applied to every auditable entity; code that must see history (restore, audit history, duplicate-hash lookup, cache revival) uses `IgnoreQueryFilters()` and filters children explicitly.
* **Partial unique indexes.** Every uniqueness rule applies to live rows only (`WHERE deleted = false`), so re-running checks or re-attaching files never collides with superseded rows.
* **Audit runs.** `audit_checks.run_no` numbers each verification run of an invoice. Re-running checks (retry-checks, attach-xml, PDF pairing, manual-key pairing) marks the previous active checks (and, when new XML lines are parsed, the previous `invoice_items`) as `deleted = true` in a first `SaveChanges`, then inserts the new run with `run_no = max(run_no) + 1` in the same transaction. `GET /api/v1/invoices/{id}` shows only the current run; `GET /api/v1/invoices/{id}/audit-history` returns all runs.
* **Foreign-currency invoices (Issue #18).** `total_*` columns keep the amounts exactly as printed on the invoice (nguyên tệ). `total_*_vnd` columns are recalculated by `Invoice.RecalculateVndTotals()` on every save (`InvoiceVndTotalsSaveChangesInterceptor`): VND or empty `DVTTe` → rate 1; foreign currency with `TGia > 0` → `ROUND(amount × TGia, 0)` (half away from zero); foreign currency without a valid `TGia` → `NULL` plus a `MATH` WARNING `EXCHANGE_RATE_MISSING`. Every sum (invoice list `totalAmountSum`, report summary, top partners, monthly trend, Excel statement) adds only `total_*_vnd`, and reports `unconvertedInvoiceCount` instead of adding original-currency amounts to VND.
* **MATH check: discount lines and VAT-rate summary (Issue #19).** A commercial-discount line (`TChat=3`) lowers the taxable base by `|ThTien|`; when it carries its own `TThue` (whatever its sign), `|TThue|` is subtracted from the line-VAT sum and checked against `|ThTien| × TSuat`. Lines are grouped by normalized `TSuat` (discount lines count negative) and each group is compared with the matching `<THTTLTSuat><LTSuat>` row (`ThTien`, `TThue`); a difference, or a summary row with no matching lines, fails with `VAT_RATE_SUMMARY_MISMATCH`. Aggregate comparisons (line-VAT total, per-rate groups) allow `max(tolerance, ceil(lines × 0.5))` đồng, because every line is rounded separately. A single-rate invoice with an invoice-level discount (`TTCKTMai`) may also declare the summary net of that discount. The rate check is skipped when a taxable line has no `TSuat`. `details.vatRateSummary` is `MATCHED`, `MISMATCHED`, `SKIPPED` or `NOT_PRESENT`.
* **Exceptions.**
  * `audit_logs` is append-only: rows are never updated or deleted, so it keeps its own `created_at` and `user_id` and has no `deleted`/`updated_*` columns.
  * `revoked_refresh_tokens` is a security deny-list, not business data. Rows whose `expires_at` has passed are hard-deleted in batches by `JwtTokenService` each time a refresh token is revoked. This is the only allowed hard delete; the rows carry no business history, and the table has no audit columns.

### 2.2 DDL

```sql
CREATE EXTENSION IF NOT EXISTS "pgcrypto";

CREATE TABLE companies (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(255) NOT NULL,
    tax_code VARCHAR(14) NOT NULL,
    legacy_tax_code VARCHAR(14),
    address TEXT,
    settings_json JSONB NOT NULL DEFAULT '{"roundingTolerance": 1, "priceSpikeThresholdPct": 15, "certExpiryAlertDays": [30, 14, 7]}'::jsonb,
    deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_user UUID,
    updated_date TIMESTAMPTZ,
    updated_user UUID
);

CREATE TABLE users (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    company_id UUID NOT NULL,                   -- -> companies.id (application-enforced)
    email VARCHAR(255) NOT NULL,
    password_hash TEXT NOT NULL,
    full_name VARCHAR(150) NOT NULL,
    role VARCHAR(20) NOT NULL CHECK (role IN ('ADMIN', 'ACCOUNTANT', 'OWNER')),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_user UUID,
    updated_date TIMESTAMPTZ,
    updated_user UUID
);

CREATE UNIQUE INDEX ux_users_email ON users (email) WHERE deleted = FALSE;
CREATE INDEX ix_users_company_id ON users (company_id);

CREATE TABLE invoices (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    company_id UUID NOT NULL,                   -- -> companies.id (application-enforced)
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
    currency_code VARCHAR(10) NOT NULL DEFAULT 'VND', -- DVTTe, normalized (empty/VNĐ -> VND)
    exchange_rate DECIMAL(18, 4),               -- TGia as declared; 1 for VND; NULL when a foreign invoice has no TGia
    total_before_tax DECIMAL(18, 2) NOT NULL DEFAULT 0,  -- original currency (nguyên tệ)
    total_discount DECIMAL(18, 2) NOT NULL DEFAULT 0,
    total_vat DECIMAL(18, 2) NOT NULL DEFAULT 0,
    total_amount DECIMAL(18, 2) NOT NULL DEFAULT 0,
    total_before_tax_vnd DECIMAL(18, 2),        -- converted to VND; NULL = cannot convert (missing/invalid TGia)
    total_discount_vnd DECIMAL(18, 2),
    total_vat_vnd DECIMAL(18, 2),
    total_amount_vnd DECIMAL(18, 2),
    lifecycle_status VARCHAR(20) NOT NULL DEFAULT 'ORIGINAL'
        CHECK (lifecycle_status IN ('ORIGINAL', 'REPLACED', 'ADJUSTED', 'CANCELLED')),
    related_invoice_ref JSONB,                  -- TTHDLQuan parsed metadata
    audit_status VARCHAR(20) NOT NULL
        CHECK (audit_status IN ('VERIFIED', 'PENDING_XML', 'WARNING', 'INVALID', 'MANUAL_REVIEW')),
    deleted_reason TEXT,
    deleted_by UUID,                            -- -> users.id (application-enforced)
    deleted_at TIMESTAMPTZ,
    deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_user UUID,
    updated_date TIMESTAMPTZ,
    updated_user UUID
);

CREATE UNIQUE INDEX ux_invoices_unique_active
    ON invoices (company_id, seller_tax_code, template_code, serial_code, invoice_number)
    WHERE deleted = FALSE;

CREATE INDEX ix_invoices_company_date_status
    ON invoices (company_id, direction, issue_date DESC, audit_status)
    WHERE deleted = FALSE;

CREATE INDEX ix_invoices_deleted_by ON invoices (deleted_by);

CREATE TABLE invoice_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    invoice_id UUID NOT NULL,                   -- -> invoices.id (application-enforced, no cascade)
    line_no INT NOT NULL,
    item_code VARCHAR(50),
    item_name VARCHAR(500) NOT NULL,
    unit VARCHAR(50),
    quantity DECIMAL(18, 6) NOT NULL DEFAULT 0,
    unit_price DECIMAL(18, 2) NOT NULL DEFAULT 0,
    discount_amount DECIMAL(18, 2) NOT NULL DEFAULT 0,
    vat_rate VARCHAR(20),                       -- e.g., "0%", "8%", "10%", "KCT", NULL
    vat_amount DECIMAL(18, 2) NOT NULL DEFAULT 0,
    line_total DECIMAL(18, 2) NOT NULL DEFAULT 0,
    deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_user UUID,
    updated_date TIMESTAMPTZ,
    updated_user UUID
);

CREATE INDEX ix_invoice_items_price_history
    ON invoice_items (item_name, invoice_id) WHERE deleted = FALSE;

CREATE INDEX ix_invoice_items_invoice_line_active
    ON invoice_items (invoice_id, line_no) WHERE deleted = FALSE;

CREATE TABLE invoice_files (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    invoice_id UUID NOT NULL,                   -- -> invoices.id (application-enforced, no cascade)
    file_type VARCHAR(10) NOT NULL CHECK (file_type IN ('XML', 'PDF')),
    original_filename VARCHAR(255) NOT NULL,
    object_key VARCHAR(512) NOT NULL,
    sha256_hash CHAR(64) NOT NULL,
    file_size_bytes BIGINT NOT NULL,
    uploaded_by UUID NOT NULL,                  -- -> users.id (application-enforced)
    uploaded_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_user UUID,
    updated_date TIMESTAMPTZ,
    updated_user UUID
);

CREATE UNIQUE INDEX ux_invoice_files_invoice_object_key
    ON invoice_files (invoice_id, object_key) WHERE deleted = FALSE;
CREATE INDEX ix_invoice_files_object_key ON invoice_files (object_key);
CREATE INDEX ix_invoice_files_sha256 ON invoice_files (sha256_hash);
CREATE INDEX ix_invoice_files_uploaded_by ON invoice_files (uploaded_by);

CREATE TABLE audit_checks (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    invoice_id UUID NOT NULL,                   -- -> invoices.id (application-enforced, no cascade)
    run_no INT NOT NULL DEFAULT 1,              -- verification run number per invoice
    check_code VARCHAR(30) NOT NULL CHECK (check_code IN (
        'SIGNATURE', 'SIGNING_TIME', 'CA_CHAIN', 'MATH', 'TAX_CODE', 'PDF_CROSSCHECK'
    )),
    status VARCHAR(25) NOT NULL CHECK (status IN (
        'PASS', 'WARNING', 'FAIL', 'UNVERIFIED_EXTERNAL'
    )),
    message TEXT NOT NULL,
    details_json JSONB,
    checked_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    deleted BOOLEAN NOT NULL DEFAULT FALSE,     -- TRUE = superseded by a later run
    created_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_user UUID,
    updated_date TIMESTAMPTZ,
    updated_user UUID
);

CREATE UNIQUE INDEX ux_audit_checks_invoice_check_code_active
    ON audit_checks (invoice_id, check_code) WHERE deleted = FALSE;
CREATE INDEX ix_audit_checks_invoice_run_no ON audit_checks (invoice_id, run_no);

CREATE TABLE partner_tax_cache (
    tax_code VARCHAR(14) PRIMARY KEY,
    legal_name VARCHAR(255),
    address TEXT,
    raw_response_json JSONB,
    fetched_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    deleted BOOLEAN NOT NULL DEFAULT FALSE,     -- a soft-deleted entry is revived by the next upsert
    created_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_user UUID,
    updated_date TIMESTAMPTZ,
    updated_user UUID
);

CREATE TABLE reconciliation_sessions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    company_id UUID NOT NULL,                   -- -> companies.id (application-enforced)
    source_format VARCHAR(20) NOT NULL CHECK (source_format IN ('GDT_EXCEL', 'GDT_ZIP_XML')),
    direction VARCHAR(10) NOT NULL CHECK (direction IN ('INPUT', 'OUTPUT')),
    period_from DATE NOT NULL,
    period_to DATE NOT NULL,
    summary_json JSONB NOT NULL,                -- matchedCount, missingInInternal, missingOrMismatchInGdt
    details_json JSONB NOT NULL,
    created_by UUID NOT NULL,                   -- -> users.id (application-enforced)
    deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_user UUID,
    updated_date TIMESTAMPTZ,
    updated_user UUID
);

CREATE INDEX ix_reconciliation_sessions_company_id ON reconciliation_sessions (company_id);
CREATE INDEX ix_reconciliation_sessions_created_by ON reconciliation_sessions (created_by);

CREATE TABLE revoked_refresh_tokens (           -- exception: TTL deny-list, purged after expires_at
    jti VARCHAR(64) PRIMARY KEY,
    user_id UUID NOT NULL,
    expires_at TIMESTAMPTZ NOT NULL,
    revoked_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX ix_revoked_refresh_tokens_expires_at ON revoked_refresh_tokens (expires_at);

CREATE TABLE audit_logs (                       -- exception: append-only, never updated or deleted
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
| `POST` | `/api/v1/invoices/{id}/retry-checks` | Empty body | `200 OK` Re-runs all checks as a new `run_no`; the previous run is kept with `deleted=true` | `404`, `409 AUDIT_RUN_CONFLICT` |
| `GET` | `/api/v1/invoices/{id}/audit-history` | Path: `id` (UUID) | `200 OK` `{ "invoiceId", "runs": [{ "runNo", "checkedAt", "containsCurrentChecks", "checks": [{ ..., "isCurrent", "supersededAt" }] }] }`, newest run first | `404` |
| `DELETE` | `/api/v1/invoices/{id}` | `{ "reason": "Hóa đơn nhập nhầm kỳ" }` | `200 OK` Soft-deletes (`deleted=true`) + writes `audit_logs` | `400` Missing reason, `403` |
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
