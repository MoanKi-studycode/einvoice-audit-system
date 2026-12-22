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
        CQTCA[Local /app/certs/cqt-ca]
    end

    subgraph External["External Services"]
        VQR[VietQR Business API]
        OCSP[VN CA CRL/OCSP Servers]
    end

    UI -->|HTTP/HTTPS REST via Nginx + JWT + Multipart| MW
    MW --> ING
    ING -->|SHA-256 + Raw XML/PDF| MINIO
    ING --> XML
    ING --> PDF
    XML -->|CustomTrustStore: seller signature| CA
    XML -->|CustomTrustStore: CQT signature| CQTCA
    XML -->|Revocation Check| OCSP
    XML -->|Tax Code Only| VQR
    XML --> PG
    PDF --> PG
    REC --> PG
    RPT --> PG
    RPT -->|XLSX Stream| UI
```

### 1.1 Signature Trust Stores (Issue #38)

`<MCCQT>` and `<DSCKS><CQT><Signature>` sit outside `<DLHDon>`, so the seller signature does not protect them. A CQT signature is therefore only as trustworthy as its certificate, and it is verified against a **separate** trust store:

| Store | Path (`env`) | Contents | Used for |
| :--- | :--- | :--- | :--- |
| VN CA | `/app/certs/vn-ca` (`VN_CA_CERTS_PATH`) | Commercial Root/Intermediate CAs: 2 NEAC roots + 13 intermediates (BKAV, FPT, MISA, VNPT, Viettel) | Seller signature `CA_CHAIN` |
| CQT CA | `/app/certs/cqt-ca` (`CQT_CA_CERTS_PATH`) | Government Root/Intermediate CA only: 2 VGCA roots + 6 VGCA intermediates | `<DSCKS><CQT>` certificate chain inside the `SIGNATURE` check |

Both committed stores are flat: one PEM `.cer` per CA certificate, lowercase kebab-case names, no vendor `.p7b` bundles and no subdirectories. Each store's README lists every file with its SHA-256 prefix. `RepositoryTrustStoreTests` pins the exact thumbprints and the root/intermediate split, checks that every intermediate chains to a root of its own store, and checks that the two stores share no certificate. The loader itself still accepts `.crt`, `.der`, `.p7b`, `.p7c` and subdirectories for operator-mounted stores. VGCA intermediates also serve other government bodies, so a chain to a VGCA root is never enough on its own: the signer must also match `CQT_SIGNER_NAMES`.

`CqtCertificateValidator` runs on every cryptographically valid CQT signature, using the same `X509Chain` analysis as `CA_CHAIN` (`CertificateChainAnalyzer`):
* `FAIL` (overall `INVALID`):
  * `CQT_CERT_SELF_SIGNED`: the CQT certificate itself is self-signed.
  * `CQT_CERT_UNTRUSTED`: the chain ends at a self-signed root that is not in the CQT store (also when the store is empty), or the chain is invalid.
  * `CQT_ISSUER_MISMATCH`: a forged issuer impersonates a CA that is in the CQT store.
  * `CQT_CERT_REVOKED`: the certificate has been revoked.
  * `CQT_IDENTITY_MISMATCH`: the chain is trusted but the certificate CN/O does not contain a name from `CQT_SIGNER_NAMES` (default `Tổng cục Thuế;Cục Thuế`, accent-insensitive).
* `WARNING` `CQT_TRUST_ANCHOR_MISSING` (`reason` = `NO_CQT_TRUST_ANCHORS` or `ISSUER_NOT_IN_CQT_STORE`): the chain stops before a root because the CQT store has no root, or the issuer does not reach one.
* `PASS` `CQT_CERT_TRUSTED`: only a chain that ends at a root in the CQT store and passes the identity check.

Revocation follows `CA_REVOCATION_MODE` and is reported in `cqtRevocationCheck`. Commercial CAs from `certs/vn-ca` can never vouch for a CQT signature.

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
* **Foreign-currency invoices (Issue #18).** `total_*` columns keep the amounts exactly as printed on the invoice (nguyên tệ). `total_*_vnd` columns are recalculated by `Invoice.RecalculateVndTotals()` on every save (`InvoiceVndTotalsSaveChangesInterceptor`): VND or empty `DVTTe` → rate 1; foreign currency with `TGia > 0` → `ROUND(amount × TGia, 0)` (half away from zero); foreign currency without a valid `TGia` → `NULL` plus a `MATH` WARNING `EXCHANGE_RATE_MISSING`. Every sum (invoice list `totalAmountSum`, report summary, top partners, monthly trend, Excel statement) adds only `total_*_vnd`, and reports `unconvertedInvoiceCount` instead of adding original-currency amounts to VND. The same sums leave out invoices that are deleted, `REPLACED`, `CANCELLED` or `INVALID` (`EffectiveInvoices`); only `totalsByStatus` and the Excel rows still show `INVALID` invoices.
* **MATH check: discount lines and VAT-rate summary (Issue #19).** A commercial-discount line (`TChat=3`) lowers the taxable base by `|ThTien|`; when it carries its own `TThue` (whatever its sign), `|TThue|` is subtracted from the line-VAT sum and checked against `|ThTien| × TSuat`. Lines are grouped by normalized `TSuat` (discount lines count negative) and each group is compared with the matching `<THTTLTSuat><LTSuat>` row (`ThTien`, `TThue`); a difference, or a summary row with no matching lines, fails with `VAT_RATE_SUMMARY_MISMATCH`. Aggregate comparisons (line-VAT total, per-rate groups) allow `max(tolerance, ceil(lines × 0.5))` đồng, because every line is rounded separately. A single-rate invoice with an invoice-level discount (`TTCKTMai`) may also declare the summary net of that discount. The rate check is skipped when a taxable line has no `TSuat`. `details.vatRateSummary` is `MATCHED`, `MISMATCHED`, `SKIPPED` or `NOT_PRESENT`.
* **Exceptions.**
  * `audit_logs` is append-only: rows are never updated or deleted, so it keeps its own `created_at` and `user_id` and has no `deleted`/`updated_*` columns.
  * `login_throttles` holds failed-login counters (hashed keys, no e-mail or IP in clear). Rows idle for a day are hard-deleted; like the token deny-list it carries no business history.
  * `revoked_refresh_tokens` is a security deny-list, not business data. Rows whose `expires_at` has passed are hard-deleted in batches by `JwtTokenService` each time a refresh token is revoked. Together with `login_throttles`, these are the only allowed hard deletes; the rows carry no business history, and neither table has audit columns.

### 2.2 DDL

```sql
CREATE EXTENSION IF NOT EXISTS "pgcrypto";
CREATE EXTENSION IF NOT EXISTS "pg_trgm";

CREATE TABLE companies (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(255) NOT NULL,
    tax_code VARCHAR(14) NOT NULL,
    legacy_tax_code VARCHAR(14),
    address TEXT,
    settings_json JSONB NOT NULL DEFAULT '{"roundingTolerance": 1, "priceSpikeThresholdPct": 30, "certExpiryAlertDays": [30, 14, 7]}'::jsonb,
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
    is_system_account BOOLEAN NOT NULL DEFAULT FALSE, -- Issue #109: email sync account, never logs in, hidden from user admin
    session_version INTEGER NOT NULL DEFAULT 0,  -- embedded in JWT claim `sv`; +1 revokes every access/refresh token
    sessions_revoked_at TIMESTAMPTZ,            -- last time all sessions were revoked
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
    serial_code VARCHAR(20) NOT NULL,           -- KHHDon (e.g., "C26MGL")
    invoice_number VARCHAR(20) NOT NULL,        -- SHDon (e.g., "00090913")
    issue_date DATE NOT NULL,                   -- NLap
    signing_time TIMESTAMPTZ,                   -- SigningTime (UTC)
    payment_method VARCHAR(100),                -- HTTToan as declared; NULL = not recorded (no tag, or stored before Phase 2)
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
    search_text TEXT NOT NULL GENERATED ALWAYS AS (
        lower(translate(normalize(seller_tax_code || ' ' || seller_name || ' ' || ... || coalesce(lookup_code, ''), NFC),
                        '<Vietnamese accented letters + đĐ>', '<plain letters>'))
    ) STORED,                                   -- accent/case-insensitive search key, maintained by PostgreSQL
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

CREATE INDEX ix_invoices_search_text_trgm ON invoices USING gin (search_text gin_trgm_ops);

CREATE TABLE invoice_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    invoice_id UUID NOT NULL,                   -- -> invoices.id (application-enforced, no cascade)
    line_no INT NOT NULL,
    nature INT,                                 -- TChat: 1 goods, 2 promotion, 3 discount, 4 note; NULL for rows saved before Issue #107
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

CREATE TABLE invoice_payment_confirmations (    -- Issue #105: accountant's record of the actual payment voucher
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    company_id UUID NOT NULL,                   -- -> companies.id (application-enforced)
    invoice_id UUID NOT NULL,                   -- -> invoices.id (application-enforced, INPUT only)
    status VARCHAR(30) NOT NULL CHECK (status IN ('CONFIRMED_NON_CASH', 'CONFIRMED_CASH')),
    reference VARCHAR(100),                     -- voucher / payment order number; required for CONFIRMED_NON_CASH
    payment_date DATE,                          -- required for CONFIRMED_NON_CASH, never after today (Vietnam time)
    note VARCHAR(500),
    deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_user UUID,                          -- who confirmed
    updated_date TIMESTAMPTZ,
    updated_user UUID
);

CREATE UNIQUE INDEX ux_invoice_payment_confirmations_active ON invoice_payment_confirmations (invoice_id) WHERE deleted = FALSE;
CREATE INDEX ix_invoice_payment_confirmations_company_invoice ON invoice_payment_confirmations (company_id, invoice_id);

CREATE TABLE revoked_refresh_tokens (           -- exception: TTL deny-list, purged after expires_at
    jti VARCHAR(64) PRIMARY KEY,
    user_id UUID NOT NULL,
    expires_at TIMESTAMPTZ NOT NULL,
    revoked_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    replaced_by_jti VARCHAR(64) NULL,              -- successor issued when this token was rotated
    replacement_issued_at TIMESTAMPTZ NULL,
    replacement_expires_at TIMESTAMPTZ NULL,
    consumer_fingerprint CHAR(64) NULL             -- SHA-256(client IP + User-Agent) of the rotating request
);

CREATE INDEX ix_revoked_refresh_tokens_expires_at ON revoked_refresh_tokens (expires_at);

CREATE TABLE login_throttles (                  -- exception: security counters, purged one day after last use
    throttle_key VARCHAR(80) PRIMARY KEY,       -- 'acct:' + sha256(email) or 'acip:' + sha256(email, ip); no PII stored
    failure_count INTEGER NOT NULL CHECK (failure_count >= 0),
    window_started_at TIMESTAMPTZ NOT NULL,
    locked_until TIMESTAMPTZ,
    updated_at TIMESTAMPTZ NOT NULL
);

CREATE INDEX ix_login_throttles_updated_at ON login_throttles (updated_at);

CREATE TABLE email_sync_configs (               -- Issue #108; one active row per company
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    company_id UUID NOT NULL,
    host VARCHAR(253) NOT NULL,                 -- lower-case, no scheme
    port INTEGER NOT NULL DEFAULT 993 CHECK (port BETWEEN 1 AND 65535),
    username VARCHAR(320) NOT NULL,
    password_ciphertext TEXT,                   -- 'v1.' + base64(nonce 12 | tag 16 | AES-256-GCM ciphertext); NULL after delete
    password_key_id VARCHAR(64),                -- 'k1-' + first 16 hex of SHA-256(key); NULL together with the ciphertext
    folder VARCHAR(200) NOT NULL DEFAULT 'INBOX',
    sync_from_date DATE NOT NULL,
    interval_minutes INTEGER NOT NULL DEFAULT 30 CHECK (interval_minutes BETWEEN 5 AND 1440),
    is_enabled BOOLEAN NOT NULL DEFAULT FALSE,
    deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_user UUID,
    updated_date TIMESTAMPTZ,
    updated_user UUID,
    CONSTRAINT ck_email_sync_configs_password_key CHECK ((password_ciphertext IS NULL) = (password_key_id IS NULL))
);

CREATE UNIQUE INDEX ux_email_sync_configs_company_active ON email_sync_configs (company_id) WHERE deleted = FALSE;

CREATE TABLE email_sync_logs (                  -- Issue #108 creates it, Issue #109 writes it; one row per run
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    company_id UUID NOT NULL,
    config_id UUID NOT NULL,
    trigger VARCHAR(20) NOT NULL CHECK (trigger IN ('SCHEDULED', 'MANUAL')),
    status VARCHAR(20) NOT NULL CHECK (status IN ('QUEUED', 'RUNNING', 'SUCCEEDED', 'PARTIAL', 'FAILED', 'INTERRUPTED')),
    started_at TIMESTAMPTZ NOT NULL,
    finished_at TIMESTAMPTZ,
    messages_scanned INTEGER NOT NULL,
    files_imported INTEGER NOT NULL,
    files_duplicate INTEGER NOT NULL,
    files_rejected INTEGER NOT NULL,
    files_ignored INTEGER NOT NULL,             -- attachments that are not .xml/.pdf/.zip
    messages_failed INTEGER NOT NULL,
    messages_without_attachments INTEGER NOT NULL,
    error_code VARCHAR(64),
    deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_user UUID,                          -- who pressed "Đồng bộ ngay"; NULL for scheduled runs
    updated_date TIMESTAMPTZ,
    updated_user UUID
);                                              -- the PostgreSQL system column xmin is the optimistic concurrency token

CREATE INDEX ix_email_sync_logs_company_started_at ON email_sync_logs (company_id, started_at);
CREATE INDEX ix_email_sync_logs_config_id ON email_sync_logs (config_id);
CREATE UNIQUE INDEX ux_email_sync_logs_config_open ON email_sync_logs (config_id)
    WHERE status IN ('QUEUED', 'RUNNING') AND deleted = FALSE;   -- at most one open run per mailbox

CREATE TABLE email_sync_messages (              -- Issue #109; one row per mailbox message ever processed
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    company_id UUID NOT NULL,
    config_id UUID NOT NULL,
    log_id UUID NOT NULL,                       -- run that processed it last
    folder VARCHAR(200) NOT NULL,
    uid_validity BIGINT NOT NULL,
    uid BIGINT NOT NULL,
    message_id VARCHAR(500),
    sender VARCHAR(320),                        -- shown to ADMIN/ACCOUNTANT in the history only
    subject VARCHAR(300),
    sent_at TIMESTAMPTZ,
    size_bytes BIGINT NOT NULL,
    status VARCHAR(20) NOT NULL CHECK (status IN ('IMPORTED', 'DUPLICATE', 'NO_ATTACHMENTS', 'REJECTED', 'TOO_LARGE', 'FAILED')),
    attempts INTEGER NOT NULL,
    error_code VARCHAR(64),
    files_imported INTEGER NOT NULL,
    files_duplicate INTEGER NOT NULL,
    files_rejected INTEGER NOT NULL,
    files_ignored INTEGER NOT NULL,
    result_json JSONB,                          -- [{ fileName, outcome, errorCode, invoiceId }]
    deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_date TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_user UUID,
    updated_date TIMESTAMPTZ,
    updated_user UUID
);

CREATE UNIQUE INDEX ux_email_sync_messages_key ON email_sync_messages (config_id, folder, uid_validity, uid) WHERE deleted = FALSE;
CREATE INDEX ix_email_sync_messages_log_id ON email_sync_messages (log_id);
CREATE INDEX ix_email_sync_messages_message_id ON email_sync_messages (message_id);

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

**`companies.settings_json` keys.** A missing or unusable key falls back to its default, so rows written by older versions stay readable. `PUT /admin/company` changes only the first four keys and `vatMethod`, and keeps the risk keys. A request without `vatMethod` (older clients) keeps the saved method.

| Key | Default | Meaning |
| :--- | :--- | :--- |
| `roundingTolerance` | `1` | VND tolerance of the math rules |
| `priceSpikeThresholdPct` | `30` (companies saved earlier keep their value, e.g. `15`) | Unit-price deviation that raises an alert |
| `certExpiryAlertDays` | `[30, 14, 7]` | Certificate expiry milestones |
| `maskSensitiveFieldsForOwner` | `true` | Mask CCCD/bank accounts for `OWNER` |
| `cashlessThresholdVnd` | `5000000` | Amount (VAT included) from which non-cash payment is expected |
| `workingWeek` | `MON_FRI` | `MON_FRI` or `MON_SAT`, used to find the next working day |
| `publicHolidays` | `[]` | `yyyy-MM-dd` dates treated as non-working |
| `replacedAdjustedRatioThresholdPct` | `25` | Share of replaced/adjusted invoices per vendor |
| `officeHoursStart` / `officeHoursEnd` | `08:00` / `17:30` | Office hours, Vietnam time |
| `offHoursRatioThresholdPct` | `50` | Share of invoices signed outside office hours |
| `vatMethod` | not set (read as `DEDUCTION`) | `DEDUCTION` or `DIRECT` (Issue #105). While it is not set, `GET /admin/company` returns `vatMethod: "DEDUCTION"` with `vatMethodConfigured: false` and the settings page asks an ADMIN to choose |

**Payment confirmations (Issue #105).** An invoice without an active row is `UNVERIFIED`; nothing is written for existing invoices. Each change soft-deletes the active row and inserts a new one in one transaction, so earlier confirmations stay as history, and writes one `audit_logs` row `PAYMENT_CONFIRM` per invoice with `before`/`after`. The partial unique index keeps at most one active row per invoice; two simultaneous saves end with one `409 PAYMENT_CONFIRMATION_CONFLICT`. Confirmations never change `audit_status`, `invoices` or the audit checks. For `OWNER` with masking on, digit runs of 8 or more in `reference` and `note` are masked (last 4 digits kept).

## 3. Environment Configuration (`.env.example`)

```env
POSTGRES_HOST=postgres
POSTGRES_PORT=5432
POSTGRES_HOST_PORT=5432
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
# Issue #42: every value above marked change_me / ChangeMe / minioadmin-style is a placeholder.
# Outside Development/Testing, ProductionSecretsStartupGuard (first hosted service, before seeding and
# before Kestrel listens) stops the host if JWT_SECRET is missing, < 32 bytes or a placeholder, or if
# SEED_ADMIN_PASSWORD, the effective POSTGRES_PASSWORD or MINIO_SECRET_KEY is a placeholder; DbSeeder
# refuses to create the first ADMIN without a strong SEED_ADMIN_PASSWORD. Generate with `openssl rand -base64 48`.

VIETQR_API_BASE_URL=https://api.vietqr.io/v2/business
VIETQR_TIMEOUT_SECONDS=5

EMAIL_CREDENTIAL_KEY=
EMAIL_SYNC_ALLOW_PRIVATE_HOSTS=false
EMAIL_SYNC_EXTRA_CA_PATH=
EMAIL_SYNC_CONNECT_TIMEOUT_SECONDS=15

VN_CA_CERTS_PATH=/app/certs/vn-ca
CQT_CA_CERTS_PATH=/app/certs/cqt-ca
CQT_SIGNER_NAMES=Tổng cục Thuế;Cục Thuế
CA_REVOCATION_MODE=Online
CA_REVOCATION_TIMEOUT_SECONDS=5
CA_CRL_PINNED_PATH=/app/certs/crl
CA_CRL_ARCHIVE_PATH=/app/data/crl-archive
UPLOAD_MAX_FILE_MB=10
UPLOAD_MAX_ZIP_UNCOMPRESSED_MB=50
UPLOAD_MAX_ZIP_ENTRIES=200
UPLOAD_MAX_BATCH_FILES=500
UPLOAD_MAX_BATCH_UNCOMPRESSED_MB=200

AUTH_MAX_FAILED_LOGINS_PER_ACCOUNT_IP=5
AUTH_MAX_FAILED_LOGINS_PER_ACCOUNT=20
AUTH_FAILED_LOGIN_WINDOW_MINUTES=15
AUTH_LOGIN_LOCKOUT_MINUTES=15
AUTH_LOGIN_RATE_LIMIT_PER_MINUTE=20
AUTH_REFRESH_RATE_LIMIT_PER_MINUTE=60
AUTH_SESSION_CACHE_SECONDS=30
AUTH_REFRESH_REUSE_GRACE_SECONDS=5

EDGE_NETWORK_SUBNET=172.28.0.0/24
FRONTEND_PROXY_IP=172.28.0.10
AUTH_COOKIE_SECURE=true
INTERNAL_BIND_ADDRESS=127.0.0.1
FRONTEND_BIND_ADDRESS=0.0.0.0
FRONTEND_HOST_PORT=3000
```

* `EMAIL_CREDENTIAL_KEY` (base64 of 32 random bytes, `openssl rand -base64 32`) encrypts stored mailbox passwords. Back it up separately from database backups; losing or changing it means every mailbox password has to be entered again. Empty keeps email import unavailable without blocking start-up. `EMAIL_SYNC_ALLOW_PRIVATE_HOSTS`, `EMAIL_SYNC_EXTRA_CA_PATH` and `EMAIL_SYNC_CONNECT_TIMEOUT_SECONDS` tune the connection rules of Issue #108. `EMAIL_SYNC_ENABLED` (default `false`) turns on scheduled runs; `EMAIL_SYNC_MAX_MESSAGES_PER_RUN` (200) and `EMAIL_SYNC_MAX_MESSAGE_MB` (25) bound one run (Issue #109).
* `POSTGRES_PORT` is the port the backend uses inside the Docker network and stays `5432`. `POSTGRES_HOST_PORT` only changes the port published on the host (for example `5433` when a native PostgreSQL already owns `5432`); host-side tools (`dotnet ef`, Integration Tests) then connect with `POSTGRES_HOST=localhost` and `POSTGRES_PORT=$POSTGRES_HOST_PORT`.
* `CA_REVOCATION_MODE` is `Online` (OCSP/CRL, required in production), `Offline` (cached CRLs only) or `NoCheck` (development only; `CA_CHAIN` is then always `WARNING CA_REVOCATION_NOT_CHECKED`, never `PASS`).
* Historical revocation (`CA_REVOCATION_MODE=Online`): `X509Chain` on Linux only downloads CRLs from `http://` distribution points, so certificates whose CDP is `https://` only (e.g. NEAC `https://rootca.gov.vn/crl/*.crl` for MISA-CA RS) were always `OfflineRevocation`. When `X509Chain` reports `Revoked`, `RevocationStatusUnknown` or `OfflineRevocation` for a chain element, `HistoricalRevocationChecker` re-checks that element against current revocation data (RFC 5280 §6.3 / RFC 6960): CRLs over `http`/`https` (DER or PEM) whose signature verifies with the issuer key, then OCSP (issuer or delegated `id-kp-OCSPSigning` responder). Evidence counts as `Good` only if it was issued at or after `SigningTime`, or is still current (`nextUpdate` > now); evidence issued after the certificate expired needs `ExpiredCertsOnCRL` / `archiveCutoff`. Revoked at or before `SigningTime` → `FAIL CA_CERT_REVOKED`; revoked after `SigningTime` → `WARNING CA_CERT_REVOKED_AFTER_SIGNING` (`SigningTime` is signer-asserted); no usable evidence → `WARNING CA_REVOCATION_UNKNOWN` (`revocationCheck` is `UNAVAILABLE` when a server could not be reached, `INCONCLUSIVE` when the certificate names no server or the answer is unusable); a certificate that has since expired and can no longer be proven → `WARNING CA_REVOCATION_EVIDENCE_EXPIRED`. CRLs for CA certificates are kept as signed files: every verified one is stored in `CA_CRL_ARCHIVE_PATH` (volume `crl_archive`), and `CA_CRL_PINNED_PATH` (`certs/crl`) holds pinned copies. Archived CRLs are re-verified with the issuer key on use and prove an expired CA `Good` only when one was issued between `SigningTime` and the expiry, or when the archive holds both the last CRL before and the first CRL after the expiry (consecutive `cRLNumber`), because RFC 5280 §3.3 keeps a revoked entry until it has appeared on one scheduled CRL issued after the certificate expired. Each lookup uses `CA_REVOCATION_TIMEOUT_SECONDS`, races IPv4/IPv6 connections and caches CRLs for 15 minutes.
* Evidence: every verified CRL the historical checker used is recorded as `crlSha256` (lowercase SHA-256, `;` separated) in the `CA_CHAIN` details. The evidence pack reads CRLs through `ICrlSnapshotProvider` and never writes to the archive. The report is drawn with PdfPig and the embedded Noto Sans fonts (`Infrastructure/Pdf/Fonts`, SIL OFL 1.1).
* Docker Compose passes `FRONTEND_PROXY_IP` to the backend as `TRUSTED_PROXIES`; outside Compose, set `TRUSTED_PROXIES` (IP list) or `TRUSTED_PROXY_NETWORKS` (CIDR list) directly. The list is explicit: loopback is not trusted by default, so a reverse proxy on the same host needs `TRUSTED_PROXIES=127.0.0.1` (or `::1`). When both are empty, `X-Forwarded-For`/`X-Forwarded-Proto` are ignored and a startup warning is logged.

### 3.1 Deployment Hardening (Issue #44)

* **Single public entry point.** Only the frontend nginx is published on `FRONTEND_BIND_ADDRESS:FRONTEND_HOST_PORT` (default `0.0.0.0:3000`). The backend (`5000`), PostgreSQL (`POSTGRES_HOST_PORT`), MinIO API (`9000`) and console (`9001`) are published on `INTERNAL_BIND_ADDRESS` (default `127.0.0.1`), so the LAN cannot bypass nginx or reach MinIO/PostgreSQL directly; operators use an SSH tunnel. CI still reaches PostgreSQL and MinIO on `localhost`.
* **Pinned images.** PostgreSQL is pinned to `16.16` plus digest and MinIO (`cgr.dev/chainguard/minio`, which only publishes `latest`) by digest, so builds are reproducible. Upgrade deliberately: pull, run the test suite, then replace the digest.
* **Non-root backend.** The runtime image runs as the aspnet `app` user (UID 1654); `/app/certs/*` stays world-readable and is mounted read-only, and the application directory is not writable.
* **Security headers.** nginx sends `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: strict-origin-when-cross-origin`, `Permissions-Policy`, `Cross-Origin-Opener-Policy: same-origin` and `server_tokens off` on every response, including proxied API errors, plus `Content-Security-Policy: default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; connect-src 'self'; frame-src 'self' blob:; object-src 'self' blob:; worker-src 'self' blob:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'`. `'unsafe-inline'` styles are required by Ant Design's CSS-in-JS; `blob:` frames and objects are required by the in-app PDF preview (a blob document inherits this policy and the browser PDF viewer loads as an object). No inline or `eval` script is allowed. Location blocks must not use `add_header`, otherwise nginx drops the server-level headers.
* **One upload size limit (Issue #43).** A single request may carry at most `60 MB` (`UploadRequestLimits.MaxRequestMegabytes`). nginx `client_max_body_size 60m`, the `[RequestSizeLimit]` on `POST /invoices/upload`, `POST /invoices/{id}/attach-xml` and `POST /reconciliation/run`, and the UI (`frontend/src/utils/uploadLimits.ts`) all use this value; `UploadLimitsConsistencyTests` fails if they drift. Above it nginx answers `/api/` requests with the same `413` `PAYLOAD_TOO_LARGE` problem as the API (not its HTML page), the API's `UploadRequestSizeGuard` rejects a larger declared `Content-Length` before the form is read, and Kestrel's own `413` is mapped to that problem instead of a `500`. Changing the limit means changing the constant, nginx and the UI constant together.
* **TLS and the refresh cookie.** Compose serves plain HTTP on port 3000. For any deployment reachable beyond a trusted LAN, terminate TLS in front of it (a reverse proxy such as nginx or Caddy with a certificate, forwarding to `127.0.0.1:3000` with `FRONTEND_BIND_ADDRESS=127.0.0.1`) and keep `AUTH_COOKIE_SECURE=true` (default), so the `HttpOnly; SameSite=Strict` refresh cookie is also `Secure`. Only an internal LAN accessed as `http://<LAN-IP>:3000` may set `AUTH_COOKIE_SECURE=false`; browsers otherwise refuse to store a `Secure` cookie over HTTP and every session ends when the 30-minute access token expires. The backend logs a startup warning while the flag is off; any value other than an explicit `false` keeps the cookie `Secure`.

## 4. API Endpoints Specification (`/api/v1`)

**Errors (Issue #43).** Every `4xx`/`5xx` is `application/problem+json` with a stable `errorCode`; `title` and `detail` stay technical English for logs and API clients. Model binding failures (malformed JSON, unknown enum, unparsable route value) return `400 INVALID_REQUEST_FORMAT` instead of ASP.NET's default body, and FluentValidation field messages in `errors` are Vietnamese. The UI never shows `title` or an untranslated `detail`: `frontend/src/utils/apiErrorTranslator.ts` maps every `errorCode` to Vietnamese, titles notifications by HTTP status in Vietnamese and shows the code only as a secondary "Mã lỗi" line; non-JSON answers (nginx HTML pages, timeouts, dropped connections) get a status-based Vietnamese message. `ApiErrorTranslationCoverageTests` scans the backend sources and fails when a raised `errorCode` has no Vietnamese entry (audit check codes are covered by `auditMessageTranslator.ts`).

### 4.1 Auth

| Method | Route | Request | Response (`200 OK`) | Errors |
| :--- | :--- | :--- | :--- | :--- |
| `POST` | `/api/v1/auth/login` | `{ "email": "...", "password": "..." }` | `{ "accessToken": "...", "expiresIn": 1800, "user": { "id", "fullName", "role" } }` + `Set-Cookie: refreshToken` (`HttpOnly; Secure; SameSite=Strict`) | `401` `INVALID_CREDENTIALS`; `429` `LOGIN_TEMPORARILY_LOCKED` / `RATE_LIMITED` + `Retry-After` |
| `POST` | `/api/v1/auth/refresh` | Cookie `refreshToken` | `{ "accessToken": "...", "expiresIn": 1800 }` | `401` `INVALID_REFRESH_TOKEN` / `SESSION_REVOKED` / `REFRESH_TOKEN_REUSED` / `USER_INACTIVE`; `429` `RATE_LIMITED` |
| `POST` | `/api/v1/auth/logout` | Cookie `refreshToken` | `204 No Content` | — |

**Session security (Issue #17).**
* **Refresh token rotation is atomic.** `/refresh` consumes the presented token with `INSERT INTO revoked_refresh_tokens ... ON CONFLICT (jti) DO NOTHING`; only the request that inserts the row gets new tokens. A request whose insert affects no row presented a token that was already used (parallel replay, replay after logout or a stolen cookie). It is answered `401 REFRESH_TOKEN_REUSED`, `users.session_version` is incremented (every access and refresh token of the account becomes invalid, including the one just issued to the winning request), and an `audit_logs` row `REFRESH_TOKEN_REUSE` is written. The web client already serializes refresh calls per tab.
* **Grace window for interrupted reloads.** When a browser reloads while a `/refresh` is in flight (F5 pressed twice), the server may rotate the token while the browser never receives the new cookie, so the next reload presents the consumed token again. The consuming row therefore records the successor (`replaced_by_jti`, its issue and expiry time) and a SHA-256 fingerprint of the client IP and User-Agent. A token that was already consumed is accepted again only when all of these hold: it was consumed less than `AUTH_REFRESH_REUSE_GRACE_SECONDS` ago (default 5 s, maximum 30, `0` disables), the client IP is known, the IP and User-Agent fingerprint matches, and the successor has not been used yet. The response then re-signs **the same successor** (same `jti`, issue and expiry time, so the token is byte-identical); no independent token chain is created, and parallel requests from the same browser all receive that one successor. A replay after the window, from another IP or browser, of an older generation (its successor was already rotated), or of a token revoked by logout still gets `401 REFRESH_TOKEN_REUSED` and revokes every session.
* **Session version.** Access and refresh tokens carry the claim `sv = users.session_version`. `JwtBearerEvents.OnTokenValidated` rejects a token when the user no longer exists, is inactive or soft-deleted, belongs to another company, has another role, or has a different `session_version` (`401 SESSION_REVOKED`). The check reads a per-user snapshot from `IMemoryCache` (`AUTH_SESSION_CACHE_SECONDS`, default 30 s); every admin change to a user evicts it, so on a single API instance the effect is immediate. With several instances, the cache duration is the longest delay.
* **Admin actions revoke sessions.** Locking a user, changing the role, resetting the password or soft-deleting the user (`DELETE /admin/users/{id}`) increments `session_version` and sets `sessions_revoked_at`, which revokes every active refresh token as well.
* **Brute-force protection.** ASP.NET Core rate limiting (fixed window per client IP: `AUTH_LOGIN_RATE_LIMIT_PER_MINUTE` for `/login`, `AUTH_REFRESH_RATE_LIMIT_PER_MINUTE` for `/refresh`) answers `429 RATE_LIMITED`. Failed logins are also counted in `login_throttles` per account+IP (`AUTH_MAX_FAILED_LOGINS_PER_ACCOUNT_IP`) and per account (`AUTH_MAX_FAILED_LOGINS_PER_ACCOUNT`) within `AUTH_FAILED_LOGIN_WINDOW_MINUTES`. Past either limit, login is refused with `429 LOGIN_TEMPORARILY_LOCKED` and `Retry-After` for `AUTH_LOGIN_LOCKOUT_MINUTES`, before the password is checked. Unknown, inactive and existing accounts are counted and answered the same way, so the response does not reveal whether an e-mail exists. A successful login clears both counters. The per-account limit stops distributed guessing, at the cost that an attacker can delay a victim's login for one lockout period.
* **Client IP.** Rate limits and counters use the IP from `X-Forwarded-For` only when the request comes from a proxy listed in `TRUSTED_PROXIES` or `TRUSTED_PROXY_NETWORKS`. Docker Compose pins the frontend nginx container to `FRONTEND_PROXY_IP` on the `edge` network for this. With no trusted proxy configured, forwarded headers are disabled entirely (ASP.NET Core would otherwise accept them from any address when both lists are empty), and only the last hop is read (`ForwardLimit = 1`).

### 4.2 Ingestion & Invoice Management

| Method | Route | Request | Response | Errors |
| :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/invoices/upload-limits` | **`ADMIN` or `ACCOUNTANT` only** | `200 OK` `{ "maxFileMegabytes": 10, "maxZipUncompressedMegabytes": 50, "maxZipEntries": 200, "maxBatchFiles": 500, "maxBatchUncompressedMegabytes": 200, "maxRequestMegabytes": 60 }` (effective values from `UPLOAD_MAX_*`) | `403` for `OWNER` |
| `POST` | `/api/v1/invoices/upload` | `multipart/form-data`: `files[]` (`.xml`, `.pdf`, `.zip`), `direction` (`INPUT`/`OUTPUT`); at most `60 MB` per request | `200 OK` Batch result summary (see JSON sample below) | `400` Invalid Magic Bytes / Zip Slip / Size limit, `413 PAYLOAD_TOO_LARGE` |
| `GET` | `/api/v1/invoices` | Query: `direction`, `status`, `fromDate`, `toDate`, `search` (accent- and case-insensitive substring over tax codes, partner names, invoice number, serial, MCCQT, lookup code; a term shaped like the printed serial, e.g. `2C26MGL` or `2C26M`, also matches template code + serial prefix; `đ` = `d`), `page`, `pageSize` | `200 OK` `{ "items": [...], "totalCount": 42, "totalAmountSum": 15400000 }` | `401`, `403` |
| `GET` | `/api/v1/invoices/{id}` | Path: `id` (UUID) | `200 OK` Full invoice + `items[]` + `files[]` + `auditChecks[]` + `paymentConfirmation` (`status`, `reference`, `paymentDate`, `note`, `confirmedByName`, `confirmedAt`) | `404` |
| `PUT` | `/api/v1/invoices/payment-confirmations` | **`ADMIN` or `ACCOUNTANT`**; `{ "invoiceIds": [...1–200], "status": "CONFIRMED_NON_CASH" \| "CONFIRMED_CASH" \| "UNVERIFIED", "reference", "paymentDate": "yyyy-MM-dd", "note" }`. `UNVERIFIED` cancels the confirmation | `200 OK` `{ invoiceIds, status, changedCount }`. All or nothing | `400 VALIDATION_ERROR`, `400 PAYMENT_DATE_IN_FUTURE`, `400 PAYMENT_CONFIRMATION_OUTPUT_INVOICE`, `404 PAYMENT_CONFIRMATION_INVOICE_NOT_FOUND` (missing, deleted or other company), `409 PAYMENT_CONFIRMATION_CONFLICT`, `403` |
| `POST` | `/api/v1/invoices/{id}/attach-xml` | `multipart/form-data`: `file` (`.xml`) | `200 OK` Updated invoice + re-run audit results | `400` Key mismatch, `404`, `413 PAYLOAD_TOO_LARGE` |
| `PATCH` | `/api/v1/invoices/{id}/manual-key` | `{ "sellerTaxCode", "templateCode", "serialCode", "invoiceNumber", "issueDate", "totalAmount" }` | `200 OK` Updates `MANUAL_REVIEW` record & attempts auto-pair | `400`, `409` Duplicate |
| `POST` | `/api/v1/invoices/{id}/retry-checks` | Empty body | `200 OK` Re-runs all checks as a new `run_no`; the previous run is kept with `deleted=true` | `404`, `409 AUDIT_RUN_CONFLICT` |
| `GET` | `/api/v1/invoices/{id}/audit-history` | Path: `id` (UUID) | `200 OK` `{ "invoiceId", "runs": [{ "runNo", "checkedAt", "containsCurrentChecks", "checks": [{ ..., "isCurrent", "supersededAt" }] }] }`, newest run first | `404` |
| `DELETE` | `/api/v1/invoices/{id}` | `{ "reason": "Hóa đơn nhập nhầm kỳ" }` | `200 OK` Soft-deletes (`deleted=true`) + writes `audit_logs` | `400` Missing reason, `403` |
| `GET` | `/api/v1/invoices/{id}/files/{fileId}/download` | **`ADMIN` or `ACCOUNTANT` only** (`RequireAccountantOrAdmin`); also used for PDF preview | `200 OK` Binary stream (`application/xml` or `application/pdf`), audit log `DOWNLOAD` | `403` for `OWNER` (original files are never masked), `404` |
| `GET` | `/api/v1/invoices/{id}/evidence-pack` | **`ADMIN` or `ACCOUNTANT` only** (`RequireAccountantOrAdmin`) | `200 OK` `application/zip` with `bien-ban-hau-kiem.pdf`, `original/`, `crl/`, `manifest.json` (SHA-256 per file); read-only, audit log `DOWNLOAD` with the manifest hash | `403` for `OWNER`, `404`, `409 EVIDENCE_PACK_XML_REQUIRED`, `409 STORED_FILE_HASH_MISMATCH` |
| `POST` | `/api/v1/invoices/export-zip` | **`ADMIN` or `ACCOUNTANT` only** (`RequireAccountantOrAdmin`); `{ "invoiceIds": ["uuid1", "uuid2"] }` | `200 OK` `application/zip` structured as `YYYY/MM/{SellerTaxCode}/`, audit log `DOWNLOAD` | `400`, `403` for `OWNER` |

**Sample Response — `POST /api/v1/invoices/upload`:**
```json
{
  "totalFilesReceived": 4,
  "processed": [
    {
      "filename": "2C26MGL_00090913.xml",
      "outcome": "CREATED_OR_PAIRED",
      "invoiceId": "8f2a9c10-...",
      "auditStatus": "VERIFIED",
      "warnings": ["MST_12_TO_10_MAPPED: 099000000243 -> 9900000101 (CN matched)"]
    },
    {
      "filename": "2C26MGL_00090913.pdf",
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
| `POST` | `/api/v1/reconciliation/run` | `multipart/form-data`: `file` (GDT `.xlsx` or `.zip`, at most `60 MB`), `direction`, `periodFrom`, `periodTo` | `200 OK` `{ "sessionId", "matched": [...], "missingInInternal": [...], "missingOrMismatchInGdt": [...] }`; `413 PAYLOAD_TOO_LARGE` above the limit |
| `GET` | `/api/v1/reports/summary` | Query: `direction`, `fromDate`, `toDate` | `200 OK` Totals by status, monthly trend, top partners, `priceAnomalies[]`, `expiringCertAlerts[]` |
| `GET` | `/api/v1/reports/tax-risk-radar` | Query: `direction`, `fromDate`, `toDate`, `severity`, `ruleCode`, `includeInputNumberGaps`, `page`, `pageSize` (1–100) | `200 OK` `kpis`, paged `items[]` with `legalBases[]`, `unevaluated[]`, active thresholds; read-only. `400 INVALID_DATE_RANGE`, `VALIDATION_ERROR`, `INVALID_REQUEST_FORMAT` |
| `GET` | `/api/v1/reports/vat-estimate` | Query: `year` (2000–2100), `periodType` (`MONTH`/`QUARTER`/`YEAR`), `period` (1–12 or 1–4; none for `YEAR`), `vatCarriedForwardVnd` (≥ 0, not stored), `group` (default `PENDING`), `page`, `pageSize` (1–100). Any role | `200 OK` period, `vatMethod`, `applicable`, VAT per group, `payableVnd` / `creditCarriedForwardVnd`, the "all vouchers supplied" scenario, `groups[]`, `reasonCounts[]`, paged `items[]` of the selected group, `disclaimer`, `dashboardNote`, `limitations[]`, `legalBases[]`. Two queries, whatever the number of invoices | `400 VALIDATION_ERROR` |
| `GET` | `/api/v1/reports/export-excel` | Query: `direction`, `fromDate`, `toDate`, `onlyVerified=true`, `format` (`STANDARD` default, `VAT_RATE_SUMMARY`, `LINE_ITEMS`; exact upper-case names) | `200 OK` `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`. `400 VALIDATION_ERROR` for an unknown `format`; `403 REPORT_FORMAT_REQUIRES_UNMASKED_DATA` when the two new formats are asked by a user whose data is masked. `audit_logs` record the format |
| `GET/PUT` | `/api/v1/admin/company` | Company profile + `settingsJson` | `200 OK` (`ADMIN` only) |
| `GET/PUT` | `/api/v1/admin/risk-thresholds` | Radar thresholds, working week, public holidays, office hours (`HH:mm:ss`) | `200 OK` (`ADMIN` only); `400 VALIDATION_ERROR` |
| `GET/PUT/DELETE` | `/api/v1/admin/email-sync` | Mailbox settings (Issue #108). `PUT` body: `host`, `port`, `username`, `password` (empty keeps the stored one), `folder`, `syncFromDate`, `intervalMinutes`, `isEnabled`. `DELETE` soft-deletes and wipes the encrypted password | `200 OK` with `hasPassword`, `passwordNeedsReentry`, `credentialStoreReady` (never the password or ciphertext); `204` on delete (`ADMIN` only). `400 EMAIL_SYNC_PASSWORD_REQUIRED` (new row, or host/port/username changed without a password), `409 EMAIL_SYNC_PASSWORD_REENTRY_REQUIRED`, `503 EMAIL_CREDENTIAL_KEY_NOT_CONFIGURED`, `404 EMAIL_SYNC_NOT_CONFIGURED` |
| `POST` | `/api/v1/admin/email-sync/test-connection` | Same connection fields; without a password the stored one is used only for the stored host, port and username | `200 OK` `{ success, errorCode, messageCount }`; `errorCode` is `EMAIL_IMAP_AUTH_FAILED`, `EMAIL_IMAP_CONNECT_FAILED`, `EMAIL_IMAP_CERTIFICATE_INVALID`, `EMAIL_IMAP_FOLDER_NOT_FOUND` or `EMAIL_IMAP_HOST_NOT_ALLOWED` (`ADMIN` only) |
| `POST` | `/api/v1/email-sync/run` | Queue a manual sync of the company mailbox (Issue #109) | `202 Accepted` `{ logId, status: "QUEUED" }`; `404 EMAIL_SYNC_NOT_CONFIGURED`, `409 EMAIL_SYNC_ALREADY_RUNNING`, `409 EMAIL_SYNC_PASSWORD_REENTRY_REQUIRED`, `503 EMAIL_CREDENTIAL_KEY_NOT_CONFIGURED` (`ADMIN`, `ACCOUNTANT`) |
| `GET` | `/api/v1/email-sync/status` | Mailbox summary, schedule, `blockedReason` (`NOT_CONFIGURED`, `CREDENTIAL_KEY_NOT_READY`, `PASSWORD_REENTRY_REQUIRED`, `PAUSED_AFTER_AUTH_FAILURE`) and the last run | `200 OK` (`ADMIN`, `ACCOUNTANT`) |
| `GET` | `/api/v1/email-sync/logs` | Query: `page`, `pageSize` (max 100); newest run first | `200 OK` `{ items, totalCount, page, pageSize }` (`ADMIN`, `ACCOUNTANT`) |
| `GET` | `/api/v1/email-sync/logs/{id}` | One run with every message it processed (sender, subject, date, size, status, attempts, error code, files with `invoiceId`) | `200 OK`; `404 EMAIL_SYNC_LOG_NOT_FOUND` (`ADMIN`, `ACCOUNTANT`) |
| `GET/POST/PATCH` | `/api/v1/admin/users` | User CRUD + Role assignment | `200 OK` (`ADMIN` only) |
| `DELETE` | `/api/v1/admin/users/{id}` | `{ "reason": "..." }` soft-deletes the user (`deleted = true`, `is_active = false`) and revokes all sessions | `204 No Content` (`ADMIN` only) |
| `GET` | `/api/v1/admin/audit-logs` | Query: `action`, `userId`, `fromDate`, `toDate`, `page` | `200 OK` Paginated immutable logs (`ADMIN` only) |

**Mailbox settings (Issue #108).**
* `ISecretProtector` (Application) / `AesGcmSecretProtector` (Infrastructure, .NET `AesGcm`): 32-byte key from `EMAIL_CREDENTIAL_KEY` (base64), random 12-byte nonce per encryption, 16-byte tag, associated data `email_sync_configs:{company_id}:{id}:password`, so a ciphertext copied to another row or company does not decrypt. AES-GCM was chosen over ASP.NET Data Protection because Data Protection needs a persisted key ring and the backend container has no volume for one.
* Missing, wrong-length, all-same-byte or placeholder keys leave the protector in `KEY_MISSING` / `KEY_INVALID`: the API starts, `GET` reports `credentialStoreReady: false`, and storing a password answers `503`. A changed key gives another `password_key_id`, so the row reads `passwordNeedsReentry: true`.
* `audit_logs` get `CONFIG_UPDATE` / `EmailSyncConfig` with the host, port, username, folder, schedule and `passwordChanged`, never the password or ciphertext. `ImapConnectionSettings.ToString()` leaves the password out, MailKit's protocol logger is not enabled and failures are logged as a category and exception type only.
* `MailKitImapMailboxClient` (behind `IImapMailboxClient`): resolves the host, refuses it when any address is loopback, private, CGNAT, link-local, multicast, documentation or reserved (IPv4-mapped, 6to4 and NAT64 forms included) unless `EMAIL_SYNC_ALLOW_PRIVATE_HOSTS=true`, connects a socket to the checked address and then runs `SslOnConnect` with the original host name for SNI and certificate validation. `XOAUTH2` is removed from the offered mechanisms. Connect timeout `EMAIL_SYNC_CONNECT_TIMEOUT_SECONDS` (15 s), command timeout 60 s, one attempt per test.
* Certificates: any TLS error fails, except that `EMAIL_SYNC_EXTRA_CA_PATH` (PEM, mounted from `certs/mail-ca`) may supply an internal root when the only error is an unknown issuer; the host name must still match.
* Tests never reach a mail server: integration tests replace `IImapMailboxClient`, and unit tests use loopback sockets.

**Email sync worker (Issue #109).**
* Flow: `EmailSyncService` (API) or the schedule inserts an `email_sync_logs` row in `QUEUED` and puts its id on `IEmailSyncQueue` (in-process `Channel`). `EmailSyncWorker` (`BackgroundService` in the API) runs one run at a time through `EmailSyncRunner`; every step is wrapped so an exception is logged and the worker keeps running.
* One run per mailbox: the partial unique index `ux_email_sync_logs_config_open` and a PostgreSQL advisory lock per config (`PostgresEmailSyncLock`, held on its own connection for the whole run). Status changes use `xmin` as concurrency token. At start the worker marks `RUNNING` rows whose lock is free as `INTERRUPTED` and re-queues `QUEUED` rows; a `QUEUED` row older than 5 minutes no longer blocks a new run.
* IMAP: `IImapMailboxSession` from `MailKitImapMailboxClient.OpenSessionAsync` (same connection rules as Issue #108), folder opened `ReadOnly`, `SEARCH SINCE` the first day, `FETCH UID RFC822.SIZE ENVELOPE`, then the raw message by UID with `BODY.PEEK[]` (no `\Seen` flag) capped at `EMAIL_SYNC_MAX_MESSAGE_MB`. A drop of the connection ends the run as `FAILED` with the IMAP error code; messages already recorded stay recorded.
* Dedup key: `(config_id, folder, uid_validity, uid)`. Known UIDs are skipped except `FAILED` rows with fewer than 3 attempts. A new `UIDVALIDITY` reads the folder again, and the upload's own SHA-256 and invoice-key checks turn the copies into `DUPLICATE`.
* `MimeKitAttachmentExtractor`: walks the MIME tree (forwarded `message/rfc822` included) up to depth 10 and 50 invoice files, keeps `.xml/.pdf/.zip` by name or, for unnamed parts, by content type, strips directories and control characters from names and makes repeated names unique. Content is checked later by the normal upload guards, not here.
* Import: each message is one `IInvoiceUploadService.UploadBatchAsync(files, INPUT)` call in its own DI scope, where `CurrentUserOverride` makes `ICurrentUser` the company's system account. The upload is therefore identical to a manual upload: magic bytes, XXE, Zip Slip / Zip Bomb with `SECURITY_REJECTED` audit, duplicate checks, five-layer post-audit and the audit trail. `DomainException` (4xx) gives `REJECTED` or `DUPLICATE`; other exceptions and `FILE_PROCESSING_FAILED` give `FAILED` and a retry.
* System account: `EmailSyncSystemAccount.EnsureAsync` creates `email-sync.{companyId}@system.invalid` with `is_active = false`, `is_system_account = true` and a password hash no hasher accepts; it re-locks the row if it was changed. `AuthService` refuses login and refresh for it, `AdminService` leaves it out of list, update and delete.
* Audit: `EMAIL_SYNC` / `EmailSyncLog` for the queued request and the result of each run (counters and error code), `EMAIL_IMPORT` / `EmailSyncMessage` per message (UID, `Message-ID`, status, counters). Sender, subject and password are never written to `audit_logs`.
* Schedule (`EmailSyncSchedule`): every minute when `EMAIL_SYNC_ENABLED=true`; a mailbox is due `intervalMinutes` after its last run, doubled for each consecutive `FAILED`/`INTERRUPTED` run (up to 16×); a run that ended with `EMAIL_IMAP_AUTH_FAILED` pauses the schedule until the config is saved again.
* Tests: integration tests replace `IImapMailboxClient` with an in-memory mailbox (UID, `UIDVALIDITY`, sizes, mid-run disconnects) and run the real worker against PostgreSQL and MinIO; other factories remove the worker so test hosts never pick up each other's runs.

**Excel export formats (Issue #107).** `ReportExportService` builds three workbooks with `ClosedXML`:
* `STANDARD`: the earlier statement, one row per invoice, unchanged.
* `VAT_RATE_SUMMARY`, "Bảng kê đối chiếu nội bộ theo thuế suất (hỗ trợ lập tờ khai 01/GTGT trên HTKK)": sheets `BanRa` and `MuaVao`, groups KCT, 0%, 5%, 8%, 10%, KKKNT, other rate and not classified, a subtotal per group and a grand total. An invoice with several rates gives one row per rate. The purchase notes show the payment voucher status (Issue #105) and review warnings. It is an internal listing, not an appendix to file.
* `LINE_ITEMS`, "Bảng kê chi tiết theo dòng hàng (Flat Accounting Excel)": one flat sheet `ChiTietDongHang`, one header row, no merged cells, no totals, one row per line with the invoice data repeated. It is not the import template of any accounting software.
* Scope: the two new formats use `WhereCountedInTotals`, so `INVALID` invoices are left out; `STANDARD` keeps listing them without adding them up.
* Lines: `invoice_items.nature` keeps `TChat` for new uploads. Old rows are not backfilled; when an invoice has a row without `nature`, `InvoiceLineLoader` reads the original XML from MinIO with `IXmlInvoiceParser` (read only, at most 4 files at a time). An invoice without lines, or whose XML cannot be read, goes to "Chưa phân loại được thuế suất" with a note.
* `VatRateAllocator`: discount lines are subtracted and note lines skipped, as in `MathRuleEngine`; the shared `VatRates` helper (Application) normalises the rate text. One rate takes the invoice totals. Several rates are converted to VND at the invoice rate and the rounding difference goes to the largest group; if the lines do not match the invoice totals within the rounding tolerance, the difference stays in the not-classified group with a warning. Every invoice therefore adds up to its own `total_before_tax_vnd` and `total_vat_vnd`.
* `LINE_ITEMS` gives discount lines a negative amount and adds a "Chênh lệch so với tổng hóa đơn" row when the lines do not add up to the invoice in VND, so the VND columns add up to the same totals as the two other formats. An invoice without lines gets one "Chưa có dòng hàng" row carrying its totals.
* Cells: tax codes, serials and numbers are text (leading zeros kept), amounts are numbers, dates are dates. Text starting with `=`, `+`, `-`, `@`, tab or carriage return is stored with the quote prefix so Excel never runs it as a formula.

## 5. Test Strategy

| Suite | Scope | Infrastructure |
| :--- | :--- | :--- |
| `EInvoiceAudit.UnitTests` | XML parsing, `SignedXml` tamper/XSW cases, `SigningTime` coverage, CA chain and revocation modes, MATH/VAT rules, foreign currency, PDF cross-check, upload guards (XXE, Zip Slip, Zip Bomb, magic bytes), session security services | None (EF Core InMemory where a context is needed) |
| `EInvoiceAudit.IntegrationTests` | Full HTTP API through `WebApplicationFactory<Program>`: auth, RBAC, refresh rotation and grace window, upload/re-upload, reconciliation, reports, restore, audit history, persistence integrity (0 FK, operation-log columns, partial unique indexes) | Real PostgreSQL 16 and MinIO from `docker compose up -d postgres minio` |

* Integration tests use `[IntegrationFact]` / `[IntegrationTheory]`. Before the first test, `IntegrationInfrastructure` opens a TCP connection to the configured PostgreSQL and MinIO endpoints (same `POSTGRES_*` / `MINIO_*` resolution as the API, 3 s timeout). When either is unreachable every integration test is reported as Skipped with the endpoints in the reason, instead of failing with unrelated business assertions.
* `INTEGRATION_TESTS_REQUIRED=true` disables skipping: `ApiWebApplicationFactory` then fails fast with the same reason. CI (`.github/workflows/ci.yml`) always sets it, starts `postgres` and `minio` from `docker-compose.yml`, builds in Release with `-warnaserror`, and runs both suites plus the frontend typecheck and build.
* Integration tests never call VietQR: `ApiWebApplicationFactory` points `VIETQR_API_BASE_URL` at a closed loopback port with a 1 s timeout, so an uncached lookup ends as `VIETQR_UNAVAILABLE`. On start-up it upserts the `partner_tax_cache` row of the shared fixture seller `099000000243`; test cleanups never delete that row, so parallel test classes see the same registered name.
* Tests that need a client IP send `X-Test-Client-IP`; a test-only startup filter in `ApiWebApplicationFactory` copies it to `HttpContext.Connection.RemoteIpAddress`. The header has no effect outside the test host.
