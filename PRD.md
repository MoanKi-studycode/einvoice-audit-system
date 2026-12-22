# PRD.md — Product Requirements & Business Logic (Phase 1 MVP)

## 1. Core Objective & Scope Boundary

* **Objective:** Provide an automated post-issuance **E-Invoice Audit, Cross-Checking, and Archival Web Portal** for small businesses and household businesses in Vietnam. The workflow starts immediately after an invoice is accepted by the General Department of Taxation (GDT) and exported as `.xml`, `.pdf`, or `.zip`.
* **In-Scope (Phase 1 MVP):**
  * Single-tenant Web Portal (schema pre-structured with `company_id` for future expansion).
  * Batch upload of `.xml`, `.pdf`, `.zip` with automatic PDF↔XML pairing.
  * Multi-vendor XML parsing (MISA, VNPT, Viettel, EVN — supporting both direct `<HDon>` and `<TDiep><DLieu><HDon>`).
  * 5-layer audit engine: XMLDSig cryptographic verification (`SignedXml`), `SigningTime` + `X509Chain` (Custom Trust Store + offline warning fallback), math/VAT + anti-duplicate rules, VietQR tax code lookup, and `PdfPig` PDF↔XML cross-check.
  * End-of-period reconciliation against GDT exports (`.xlsx` or `.zip` XML).
  * Period analytics, unit-price spike detection, certificate expiry alerts, Excel statement export (`ClosedXML`), RBAC, and immutable Audit Log.
* **In-Scope (Phase 2 — Tax Risk Radar, approved 2026-12-20):**
  * Read-only risk review on top of the stored invoices: tax rules 2025–2026, cross-invoice anomalies, a radar screen and per-company thresholds (Issues #93–#96), then a long-term evidence pack (Issue #97).
  * The radar never changes `audit_status` and never re-runs the 5-layer audit. Its results are items to review, not findings of violation.
* **In-Scope (Phase 3A — VAT deduction support, approved 2026-12-22):**
  * Payment voucher confirmation and the company's VAT method (Issue #105), a VAT deduction estimate per month/quarter/year (Issue #106), internal Excel listings by tax rate and by line item (Issue #107). These are review aids, not official tax returns.
* **In-Scope (Phase 3B — Email invoice import, approved 2026-12-22):**
  * Encrypted IMAP mailbox settings (Issue #108), then a read-only sync worker that feeds attachments through the normal upload pipeline (Issue #109). Only Gmail with 2-Step Verification + App Password and company mailboxes with IMAP over TLS and a password. Microsoft 365 / Outlook.com need OAuth2 and stay out of scope.
* **Strictly Out-of-Scope (Do NOT Implement in Phase 1):**
  * Issuing/signing outgoing e-invoices (creating XML or calling USB Token/HSM to sign).
  * Email IMAP auto-sync before Phase 3B; OAuth2 mail login (Microsoft 365, Outlook.com).
  * Zalo Mini App / Zalo OA / ZNS notifications.
  * AI Vision / OCR for scanned image PDFs or bank transfer screenshots.

## 2. Functional Requirements, Acceptance Criteria & Edge Cases

### Module I — Ingestion & Pairing

#### UC-01: Single & Batch Upload (`.xml`, `.pdf`, `.zip`)
* **Actors:** Accountant, Owner, Admin.
* **Acceptance Criteria:**
  * Accepts multiple `.xml`, `.pdf`, or `.zip` files in one request (`max 10MB` per XML/PDF, whether sent alone or inside a ZIP; `max 50MB uncompressed/zip`; `max 200 entries/zip`). The per-file limit does not apply to the ZIP container itself, which may not exceed the 50MB ZIP limit (Issue #55).
  * **Batch limits (Issue #41):** the per-ZIP limits alone let one request carry many tiny, highly compressible ZIPs, so the whole request is also bounded cumulatively: at most `UPLOAD_MAX_BATCH_FILES` (default `500`) plain files plus ZIP entries, and at most `UPLOAD_MAX_BATCH_UNCOMPRESSED_MB` (default `200`) uncompressed across every file and ZIP. The multipart part count is checked before any part is buffered; each ZIP's entry count and declared size are checked against the remaining budget before any entry is read, and streamed bytes are charged as they are inflated, so lying headers still stop extraction early. A violation rejects the whole batch with `400` `UPLOAD_BATCH_TOO_MANY_FILES` or `UPLOAD_BATCH_TOO_LARGE` and writes a `SECURITY_REJECTED` audit log row.
  * **Per-file isolation in a batch (Issue #63):** a file that is merely broken never stops the others. Loose files behave like ZIP entries: `EMPTY_FILE`, `FILE_TOO_LARGE`, `INVALID_MAGIC_BYTES`, `INVALID_ZIP_ARCHIVE` (corrupted data or an unsupported compression method such as LZMA) and `ZIP_PASSWORD_PROTECTED` are listed in `rejected` (and written to `audit_logs`) while the remaining files are processed; a file that fails while being processed or saved is rolled back on its own and listed as `FILE_PROCESSING_FAILED`. When the request carries only that one file, the API returns the problem response instead. Attacks and limits (`ZIP_SLIP_DETECTED`, `ZIP_BOMB_DETECTED`, `ZIP_TOO_MANY_ENTRIES`, batch limits) still reject the whole request.
  * **Request size and error messages (Issue #43):** one upload request carries at most `60 MB` in total; nginx, the API and the UI enforce the same value. The upload page reads `GET /invoices/upload-limits` and states the per-request, batch, per-file and per-ZIP limits, shows the selected count and size, and blocks an oversized selection before sending. A request that still exceeds the limit receives `413 PAYLOAD_TOO_LARGE`, shown in Vietnamese with advice to split the batch. All API errors appear in Vietnamese, with the error code only as a secondary detail for support.
  * Validates Magic Bytes before processing; rejects spoofed extensions with `400`.
  * Computes `SHA-256` hash per raw file and stores immutable originals in MinIO under `{companyId}/{yyyy}/{MM}/{sha256}.{ext}`.
* **Edge Cases:**
  * **Zip Slip (`../` in entry path):** Immediately abort ZIP processing, return `400` (`ZIP_SLIP_DETECTED`), log security event.
  * **Duplicate raw file (`sha256_hash` already exists):** Skip re-creation, return `DUPLICATE_FILE_SKIPPED` (idempotent).

#### UC-02: Automatic PDF ↔ XML Pairing
* **Actor:** System.
* **Acceptance Criteria:**
  * Pairs PDF and XML sharing identical `(seller_tax_code, template_code, serial_code, invoice_number)` or matching `lookup_code` (`DLHDon/@Id`).
  * If only PDF is uploaded: creates invoice record with `audit_status = PENDING_XML` and displays lookup portal hint.
  * When XML is uploaded later for an existing `PENDING_XML` record: attaches XML, runs full 5-layer audit, and updates `audit_status`.
* **Edge Cases:**
  * **Scanned/Image-only PDF (`PdfPig` returns empty text or Regex fails):** Do NOT crash or reject; store PDF in MinIO, create invoice with `audit_status = MANUAL_REVIEW`, and allow accountant to manually input the pairing key (`PATCH /invoices/{id}/manual-key`).
  * **Unreadable PDF (Issue #69):** a file that starts with `%PDF-` but cannot be opened as a PDF or has no pages (corrupted, or HTML with a PDF prefix) is not a scan: it is rejected with `400 PDF_UNREADABLE`, or listed in `rejected` inside a batch, and nothing is stored. A password-protected PDF and a PDF that opens but yields no text still go to `MANUAL_REVIEW`.

---

### Module II — 5-Layer XML Audit Engine

#### UC-03: Multi-Vendor XML Parser (Circular 91/2026 / Decision 1450 & 1510)
* **Acceptance Criteria:**
  * Safely parses XML with `DtdProcessing.Prohibit` and `XmlResolver = null`.
  * Locates `<HDon>` node whether it is document root or nested under `<TDiep><DLieu><HDon>`.
  * Extracts `TTChung` (`PBan`, `THDon`, `KHMSHDon`, `KHHDon`, `SHDon`, `NLap`, `DVTTe`, `TGia`, `HTTToan`, `TTHDLQuan`), `NBan`, `NMua`, `DSHHDVu`, `TToan`, `MCCQT`, `DLQRCode`.
  * Parses all monetary numbers as `decimal` (`CultureInfo.InvariantCulture`).
  * **Declared payment method (Issue #93):** `<HTTToan>` is stored as written (first 100 characters) and grouped as `CASH`, `NON_CASH`, `MIXED` (e.g. `TM/CK`) or `UNKNOWN`. `TM/CK` does not say how the buyer actually paid, so it is never treated as cash. Invoices stored before this change stay empty ("Chưa có dữ liệu"); they are not re-read or re-audited.
  * **Numeric range (Issue #62):** every parsed number must fit its database column: amounts `numeric(18,2)`, quantities `numeric(18,6)`, `TGia` `numeric(18,4)`, VAT rate at most `1000%`; so must totals derived from line items and totals converted to VND. Anything larger is rejected with `400 INVOICE_AMOUNT_OUT_OF_RANGE` before it is stored.

#### UC-04: XML Digital Signature Verification (`SignedXml`)
* **Acceptance Criteria:**
  * Verifies `<DSCKS><NBan><Signature>` using `SignedXml.CheckSignature(cert, verifySignatureOnly: true)` with `PreserveWhitespace = true`.
  * Verifies `<DSCKS><CQT><Signature>` if present, **and** validates the CQT signing certificate against a separate CQT trust store (`CQT_CA_CERTS_PATH`, government VGCA roots only; commercial seller CAs never vouch for it). `<MCCQT>` and the CQT signature are outside the seller-signed `<DLHDon>`, so a cryptographically valid CQT signature alone proves nothing:
    * Self-signed CQT certificate, chain ending at a self-signed root outside the CQT store, forged/impersonated issuer, revoked certificate, or trusted certificate not issued to the tax authority (`CQT_SIGNER_NAMES`) → `SIGNATURE = FAIL`, overall `INVALID`.
    * Valid issuing CA but no VGCA root loaded in the CQT store (or issuer not reaching one) → `SIGNATURE = WARNING` with `CQT_TRUST_ANCHOR_MISSING` and a Vietnamese explanation; NEVER `PASS`.
    * `PASS` only when the CQT chain ends at a root in the CQT store.
  * Changing even 1 byte in `<DLHDon>` or `<SigningTime>` MUST produce `check_code = SIGNATURE`, `status = FAIL`, and overall `audit_status = INVALID`.
  * **Single invoice data element (Issue #68):** a file with more than one `<DLHDon>`, anywhere in the document and in any namespace, is `SIGNATURE = FAIL` (`SIGNATURE_MULTIPLE_INVOICE_DATA`) even when the one the system reads is correctly signed, because other software may read the unsigned one.
* **Edge Cases:**
  * **Cash-Register E-Invoice (Appendix I of Circular 91/2026/TT-BTC, QĐ1450: the 4th character of `KHHDon` is `M`, e.g. `C26MAA`, OR `MCCQT` starts with `M1-` or `M2-`):** Has ONLY `<NBan>` signature and NO `<CQT>` signature. MUST NOT flag missing `<CQT>` signature as an error. Applies to both VAT (`KHMSHDon = 1`, `MCCQT` `M1-…`) and sales (`KHMSHDon = 2`, `MCCQT` `M2-…`) cash-register invoices.
  * **Cash-register invoice without `MCCQT` (Issue #65):** only the `<CQT>` signature is waived. When `KHHDon` starts with `C` and `<MCCQT>` is missing → `SIGNATURE = WARNING` (`CQT_CODE_MISSING_FOR_CASH_REGISTER`). `MCCQT` and `DLQRCode` sit outside `<DLHDon>`, so the seller signature does not protect them: a code altered in the XML alone can only be detected by comparing it with the PDF or the GDT portal.
  * **`KHMSHDon` is NOT a cash-register marker:** it only states the invoice type (`1` = VAT invoice, `2` = sales invoice). A coded sales invoice such as `2/C26TAA` is a normal coded invoice and MUST carry a `<CQT>` signature and `<MCCQT>`; missing both is `SIGNATURE = FAIL` (`CQT_SIGNATURE_MISSING_FOR_CODED_INVOICE`), missing one is `WARNING`.

#### UC-05: Signing Time & X.509 Certificate Chain Validation
* **Acceptance Criteria:**
  * Extracts `SigningTime` via `LocalName == "SigningTime"` (handling `xmlns=""` reset inside `<SignatureProperties>`).
  * Verifies `cert.NotBefore <= SigningTime <= cert.NotAfter` (in UTC).
  * Verifies `SigningTime.Date >= NLap` (flags `WARNING` if signed before issue date or delayed abnormally).
  * Verifies `X509Chain` against `/app/certs/vn-ca` (`CustomRootTrust`) with `VerificationTime = SigningTime`.
* **Edge Cases:**
  * **Household Business 12-digit CCCD vs 10-digit Legacy Tax Code on Cert:** If `NBan/MST` (12 digits) differs from `UID=MST:...` (10 digits) in `cert.Subject`, compare normalized `CN` against `NBan/Ten` (or match `companies.legacy_tax_code`). If matched → `PASS` with informational note `MST_12_TO_10_MAPPED`; otherwise → `FAIL`.
  * **Missing Root CA in `/certs/vn-ca` or OCSP/CRL Offline/Timeout:** If `SignedXml` passed mathematically, set `CA_CHAIN` check to `WARNING` (`CA_UNVERIFIED_OFFLINE`), never `FAIL`.
  * **Issuer not in the trust store (Issue #64):** when the chain stops at a certificate whose issuer is not in `/certs/vn-ca`, set `WARNING` (`CA_UNKNOWN_ISSUER`) with the issuer name and a message separate from every revocation warning: the signer's identity is unproven, because anyone can create such a CA and leave its certificate out of the file. If the issuer's common name equals a CA in the store but the DN differs, `similarTrustedCa` names that CA and the message points out possible impersonation. `CA_UNVERIFIED_OFFLINE` remains for an empty store, a missing signer certificate or a chain that could not be built.
  * **CA expired after signing and its revocation evidence is no longer published:** `WARNING` (`CA_REVOCATION_EVIDENCE_EXPIRED`) with its own message; it must not tell the user to retry because a retry cannot change the result. Signed CRLs are archived so that later expiries remain provable.

#### UC-06: Accounting Math Rules, Buyer Tax Code & Anti-Duplicate
* **Acceptance Criteria:**
  * Per item: `| (quantity * unit_price - discount_amount) - line_total | <= roundingTolerance` (default `1 VND`).
  * Invoice totals: `| Sum(line_total) - total_discount + total_vat - total_amount | <= roundingTolerance`.
  * For `INPUT` invoices: checks `buyer_tax_code` matches company `tax_code` or `legacy_tax_code`; mismatch → `WARNING`.
  * Enforces DB unique partial index `ux_invoices_unique_active` to reject duplicate invoice submissions (`409` / `DUPLICATE_INVOICE`).
* **Edge Cases:**
  * **Replacement / Adjustment Invoices (`<TTHDLQuan>` present):** Do NOT block as duplicate. Link to referenced original invoice; if replacement (`TCHDon = 1`), update original invoice `lifecycle_status = REPLACED` and exclude replaced invoices from period financial totals. Only an active replacement or adjustment whose `audit_status` is not `INVALID` changes the original (Issue #58); when it is deleted, restored or re-audited, the original's `lifecycle_status` is recalculated. The result does not depend on upload order: an original stored after its replacement is linked on arrival, and `retry-checks` on either invoice repairs the link (Issue #57).

#### UC-07: Partner Tax Code Verification (VietQR API)
* **Acceptance Criteria:**
  * Checks `partner_tax_cache` first (TTL 30 days). On cache miss, calls `GET {VIETQR_API_BASE_URL}/{sellerTaxCode}` with 5s timeout.
  * Sends ONLY `sellerTaxCode`; never sends invoice payload.
  * Compares returned legal name against `seller_name` (case-insensitive normalized).
* **Edge Cases:**
  * **Timeout / HTTP 429 / 5xx:** Record `check_code = TAX_CODE`, `status = UNVERIFIED_EXTERNAL`, allow manual Retry via `POST /invoices/{id}/retry-checks`.

#### UC-08: PDF ↔ XML Cross-Check
* **Acceptance Criteria:**
  * Extracts `seller_tax_code`, `serial_code`, `invoice_number`, `total_amount` from PDF text via `PdfPig` + Regex.
  * Compares extracted PDF values against verified XML values.
  * Any mismatch in `total_amount` or `invoice_number` → `check_code = PDF_CROSSCHECK`, `status = FAIL`, overall `audit_status = INVALID` (`PDF_XML_TAMPER_MISMATCH`).
  * A tax authority code (`Mã CQT`) printed on the PDF that differs from `MCCQT` in the XML, or that the XML lacks → `WARNING` (`PDF_MCCQT_MISMATCH`). A PDF that prints no code is not reported.
  * **Buyer and line items (Issue #71):** when the PDF text shows a buyer block or an item table ending in quantity, unit price and amount, the buyer tax code, buyer names and each line's three numbers are compared too. A difference → `WARNING` (`PDF_CONTENT_MISMATCH`), not `FAIL`, because PDF layouts vary by vendor. Parts that cannot be located are not compared, and `comparedFields` lists what was. The UI names those fields and states that only text is compared: an image or text drawn over the original is not detected (OCR is out of scope).
  * The printed lookup code (`Mã tra cứu`, at least 10 characters, matching exactly one invoice) identifies the invoice before any other key, so a PDF whose number, serial or seller tax code was edited is still compared with its own XML and fails (Issue #59).
  * A PDF named like an XML of the same batch but belonging to another invoice is not attached to that XML; the upload result reports `PDF_FILENAME_CONTENT_MISMATCH`.

---

### Module III — Management, Archival & Period Reconciliation

#### UC-09 to UC-12: Listing, Detail Inspection, Manual XML Attachment, ZIP Export
* Filter invoices by `direction`, `audit_status`, date range, partner tax code/name.
* Detail view displays 5-layer `audit_checks`, line items, and authenticated file download stream.
* Export selected invoices as ZIP organized by `{YYYY}/{MM}/{SellerTaxCode}/`.
* Soft-delete requires mandatory `reason` and writes immutable `audit_logs` entry.

#### UC-13: End-of-Period Reconciliation with GDT (`hoadondientu.gdt.gov.vn`)
* **Acceptance Criteria:**
  * Accepts BOTH GDT exported `.xlsx` statement (parsed by column header matching via `ClosedXML`) AND GDT `.zip` batch of XML files.
  * Matches 1-to-1 against internal active invoices within `[periodFrom, periodTo]` by `(seller_tax_code, template_code, serial_code, invoice_number)` and `total_amount`.
  * Outputs 3 explicit buckets: `matched`, `missingInInternal` (on GDT but missing locally), `missingOrMismatchInGdt` (stored locally but absent/different on GDT).

---

### Module IV & V — Reports, Alerts & Administration

#### UC-14 to UC-16: Period Analytics, Price Spike Detection, Excel Export & Cert Expiry Alerts
* Every effective total (invoice list, dashboard, trend, top partners, price baseline, Excel `TỔNG CỘNG`) excludes `deleted = true`, `lifecycle_status IN ('REPLACED', 'CANCELLED')` and `audit_status = 'INVALID'`. `INVALID` invoices stay visible: they keep their own row in the status breakdown and in the Excel statement, with a note that they are not summed.
* Flags `priceAnomalies` when an item's unit price in VND rises or falls by more than `priceSpikeThresholdPct` (default `30%` for new companies; a saved value is kept) against the **median** of earlier invoices from the same seller, for the same item name and unit. At least 3 earlier invoices are required, and the item is skipped when more than a third of its earlier prices already differ from the median by more than the threshold (a generic name such as "fresh flowers" has no stable price to compare). The dashboard and the tax risk radar share one detector (Issue #95); the dashboard lists the 50 largest changes, increases first.
* Scans `X509Certificate2.NotAfter` of the company's own outgoing invoice certificates and displays warnings at `30 / 14 / 7` days before expiry.
* Exports standard accounting Excel statement (`.xlsx`) via `ClosedXML` with option `onlyVerified=true`.
* **Excel formats (Issue #107):** a selector on the dashboard offers three files:
  * `STANDARD`: the statement above, unchanged when no format is given.
  * `VAT_RATE_SUMMARY`, "Bảng kê đối chiếu nội bộ theo thuế suất (hỗ trợ lập tờ khai 01/GTGT trên HTKK)": sales and purchase sheets grouped by KCT, 0%, 5%, 8%, 10%, KKKNT, other and not classified, with subtotals. Grouped by tax rate, not by purpose of use as the old 01-2/GTGT form was. Purchase notes show the payment voucher status and review warnings.
  * `LINE_ITEMS`, "Bảng kê chi tiết theo dòng hàng (Flat Accounting Excel)": one flat sheet, one row per line, for the accountant to map columns when importing into accounting software.
  * The two new formats leave out `INVALID` invoices, split lines by rate with discount lines subtracted, read the original XML for invoices saved before the line nature was stored, and never guess a rate: what cannot be classified is shown in its own group with a warning. The VND totals of the three files match on the same scope.
  * `OWNER` users whose data is masked get `403` for the two new formats, since a masked tax code makes the file unusable; the screen hides those two options for `OWNER`. An unknown format returns `400`.
  * None of these files is presented as a form to file, an HTKK import file or an accounting software template.

#### UC-17 & UC-18: RBAC, Data Masking & Immutable Audit Log
* Roles: `ADMIN` (full access + settings + users + audit logs), `ACCOUNTANT` (upload, audit, reconcile, export, soft-delete), `OWNER` (read-only dashboard, reports, invoices and past GDT reconciliation results; cannot upload, run reconciliation, delete or restore; masked sensitive fields if configured, including 12-digit tax codes inside audit check messages, `detailsJson`, the audit history and certificate alerts). The UI hides every action a role cannot perform instead of letting it fail with 403.
* **Original file access (Issue #40):** Downloading an original XML/PDF (`GET /invoices/{id}/files/{fileId}/download`, which also backs the in-app PDF preview) the bulk ZIP export (`POST /invoices/export-zip`) and the evidence pack (`GET /invoices/{id}/evidence-pack`) are restricted to `ADMIN` and `ACCOUNTANT`. Original files carry the unmasked 12-digit personal tax codes (CCCD) and bank accounts, so serving them to `OWNER` would bypass data masking. `OWNER` always receives `403 FORBIDDEN` (`application/problem+json`), regardless of `maskSensitiveFieldsForOwner`, and a refused request writes no `DOWNLOAD` audit log row. The UI hides "Tải tệp gốc", "Xem trước PDF", "Tải ZIP đã chọn", "Xuất hồ sơ chứng cứ" and the row selection for `OWNER`, showing a Vietnamese note instead.
* **Default secrets in production (Issue #42):** Outside the `Development` and `Testing` environments the API refuses to start (critical log naming the variables, never their values) while `JWT_SECRET` is missing, shorter than 32 bytes or a published placeholder, or while `SEED_ADMIN_PASSWORD`, the effective `POSTGRES_PASSWORD` or `MINIO_SECRET_KEY` is a placeholder (`change_me…`, `ChangeMe@123`, `minioadmin`, …). The initial `ADMIN` is never seeded with the fallback `ChangeMe@123` there: `SEED_ADMIN_PASSWORD` must be set to a strong value while no admin exists. `Development`/`Testing` keep the sample values and only log warnings.
* `audit_logs` records `UPLOAD`, `VERIFY`, `SOFT_DELETE`, `DOWNLOAD`, `RECONCILE`, `CONFIG_UPDATE`, `LOGIN`, `PAYMENT_CONFIRM` with no update/delete endpoints.

---

### Module VI — Tax Risk Radar (Phase 2)

#### UC-19: Tax Rules 2025–2026 (Issue #94)
* **Actor:** System, on request. Read-only: nothing is stored, no audit is re-run, `audit_status` never changes, and the upload flow does not call it.
* **Legal basis by issue date** (checked against the Official Gazette text on 2026-12-20, kept in `LegalBasisCatalog`):

| Rule | Issued before 2026-07-01 | Issued from 2026-07-01 |
| :--- | :--- | :--- |
| `TAX_CASHLESS_SINGLE` (from 2025-07-01) | Article 26, Decree 181/2025 | Same; instalment purchases also follow Article 4, Decree 144/2026 (from 2026-06-20) |
| `TAX_SPLIT_INVOICE_DAY` (from 2025-07-01) | Clause 3 Article 26, Decree 181/2025 | Same |
| `TAX_LATE_SIGNING` (from 2025-06-01) | Clause 9 Article 10, Decree 123/2020, amended by point c clause 7 Article 1, Decree 70/2025 | Point 7 of the Appendix, Decree 254/2026 |
| `TAX_POST_2025_CANCELLED` (from 2025-06-01) | Article 19, Decree 123/2020, amended by clause 13 Article 1, Decree 70/2025 | Clause 1 Article 10, Circular 91/2026 |

* **Rules:**
  * `TAX_CASHLESS_SINGLE`: `INPUT` invoice of at least `cashlessThresholdVnd`, VAT included. `CASH` → `HIGH`; `MIXED` or `UNKNOWN` → `INFO` ("check the bank document"); `NON_CASH` → nothing.
  * `TAX_SPLIT_INVOICE_DAY`: two or more `INPUT` invoices of one seller on one day, each below the threshold, adding up to at least the threshold. Any `CASH` → `HIGH`; any `MIXED`/`UNKNOWN` → `MEDIUM`; all `NON_CASH` → `INFO`.
  * **Accountant confirmation (Issue #106):** an invoice confirmed `CONFIRMED_NON_CASH` (Issue #105) gets no cashless warning; in a same-day group it is dropped from the list and the message counts it as confirmed, and the group disappears when every invoice is confirmed. `CONFIRMED_CASH` counts as cash (`HIGH`), even when the invoice says `CK`. Cancelling the confirmation brings the warning back. Which invoices need a voucher is decided by one shared function (`CashlessVoucherScope`) for the radar and the VAT estimate.
  * `TAX_LATE_SIGNING`: the Vietnam date of the trusted signing time is later than the next working day after the issue date (`workingWeek`, `publicHolidays`) → `MEDIUM`. Data sent in a summary table is exempt by law, but the XML does not show it, so the message says so.
  * `TAX_POST_2025_CANCELLED`: `lifecycle_status = CANCELLED`, or `STATUS_MISMATCH_GDT_CANCELLED` in the latest reconciliation session that found the invoice on the GDT side → `MEDIUM`.
* **Difference from audit layer 2:** `SIGNING_DELAYED` counts calendar days, so an invoice issued on Friday and signed on Monday is `WARNING` there but on time here. Layer 2 measures abnormal delay; this rule applies the legal deadline.
* **Exclusions:** soft-deleted, `INVALID`, `REPLACED` and `CANCELLED` invoices are left out, except that the cancellation rule keeps cancelled ones. Invoices that cannot be converted to VND, or have no trusted signing time, are reported as not evaluated instead of being passed silently.

#### UC-20: Anomaly Detectors (Issue #95)
* Same read-only contract as UC-19. Percentages and minimum sample sizes are product choices, not legal limits.

| Detector | Condition | Severity | Invoices considered |
| :--- | :--- | :--- | :--- |
| `ANOMALY_PRICE_SPIKE` | Unit price differs from the median of at least 3 earlier invoices by more than `priceSpikeThresholdPct`; items without a stable earlier price are reported as not evaluated (`PRICE_NOT_STABLE`) | Rise `MEDIUM`, fall `INFO` | Excludes soft-deleted, `INVALID`, `REPLACED`, `CANCELLED`, adjustment invoices (they carry only the difference) and amounts that cannot be converted to VND |
| `ANOMALY_VENDOR_BEHAVIOR` (`INPUT`) | Seller with at least 5 invoices in the period and more than `replacedAdjustedRatioThresholdPct` of them `REPLACED` or `ADJUSTED` | `MEDIUM` | Excludes soft-deleted and `INVALID`; keeps `REPLACED` and `CANCELLED` |
| `ANOMALY_VENDOR_BEHAVIOR` (`INPUT`) | Seller with at least 5 invoices with a trusted signing time and more than `offHoursRatioThresholdPct` of them signed outside office hours, at weekends or on holidays (Vietnam time) | `INFO` | Same as above |
| `ANOMALY_NUMBER_GAP` (`OUTPUT`; `INPUT` only when asked) | Numbers between the lowest and highest stored number of one seller, template, serial and year are not stored | `INFO` | Keeps `REPLACED` and `CANCELLED`; soft-deleted and `INVALID` numbers are listed separately |

* A number gap is never called a missing or lost invoice: the file may simply not have been uploaded, and clause 3 Article 10 of Decree 123/2020 (before 2026-07-01) and point 2 of the Appendix of Decree 254/2026 both allow non-consecutive numbering under conditions. Gaps are computed over the whole calendar year, not the filtered dates, and returned as ranges.

#### UC-21: Radar Screen & Risk Thresholds (Issue #96)
* **Actor:** `ADMIN`, `ACCOUNTANT` and `OWNER` view the radar; only `ADMIN` reads or changes thresholds.
* `GET /reports/tax-risk-radar` filters by date range, direction, severity and rule, sorts by severity, and pages the result. Default dates match the dashboard (last 12 months).
* **KPIs** cover every filtered finding, not the current page: total findings, review amount, signing-time plus cash-threshold findings, and split groups. The review amount adds each invoice once, skips amounts without a VND conversion, and ignores `ANOMALY_NUMBER_GAP`, whose invoices only mark the ends of a range.
* Invoices that could not be evaluated are counted by reason (`AMOUNT_NOT_CONVERTED`, `SIGNING_TIME_UNAVAILABLE`, `PRICE_NOT_STABLE`).
* Masking for `OWNER` follows `maskSensitiveFieldsForOwner` for seller tax codes, seller names, messages and metrics.
* Thresholds (`GET/PUT /admin/risk-thresholds`): cash threshold, working week, public holidays, replaced/adjusted ratio, office hours, off-hours ratio. Saving changes only these keys and writes `CONFIG_UPDATE` with the values before and after. The list of public holidays starts empty: until it is filled in, a signing deadline that falls on a holiday is computed too early.
* The screen always shows: "Công cụ hỗ trợ rà soát, đối chiếu. Kết quả không phải kết luận vi phạm và không thay thế tư vấn pháp lý hoặc tư vấn thuế." Filters are kept in the URL.

#### UC-22: Post-Audit Evidence Pack (Issue #97)
* **Actor:** `ADMIN`, `ACCOUNTANT`. `OWNER` receives `403` because the pack holds unmasked original files.
* `GET /invoices/{id}/evidence-pack` returns one `.zip`:
  * `bien-ban-hau-kiem.pdf`: "Biên bản Kết quả Hậu kiểm", built from the stored checks. Exporting never runs an audit, never changes `audit_status` and never writes to the CRL archive.
  * `original/`: the uploaded XML and PDF, byte for byte.
  * `crl/`: archived or pinned CRLs whose issuer is in the seller signature's certificate chain.
  * `manifest.json`: format version, creation time (UTC), application version, audit runs, every other file with its path, size, SHA-256 and source, and the missing evidence. It does not list its own hash; that hash is written to the `DOWNLOAD` audit log row, which holds no tax code or name.
* **CRL usage is never guessed.** New audits store `crlSha256` in the `CA_CHAIN` details when the historical revocation checker used a verified CRL; the conclusion is unchanged. Only those CRLs are marked `USED_IN_AUDIT`. Others are `ARCHIVED_SAME_ISSUER`.
* **Missing evidence** is listed in both the report and the manifest: `PDF_NOT_AVAILABLE`, `CRL_USAGE_NOT_RECORDED`, `CRL_USED_NOT_ARCHIVED`, `CRL_NOT_AVAILABLE`, `SIGNER_REVOCATION_DATA_NOT_STORED`. The last one is normal: only CRLs that cover CA certificates are archived, not the CRL or OCSP response for the signer's own certificate.
* **Integrity:** each original is re-hashed against `invoice_files.sha256_hash`. A mismatch stops the export with `409 STORED_FILE_HASH_MISMATCH`. An invoice without XML returns `409 EVIDENCE_PACK_XML_REQUIRED`; a deleted invoice or another company's invoice returns `404`.
* **Limits stated in the report:** hashes detect changes against the manifest but do not prove when the pack was made; there is no independent timestamp, PAdES or XAdES long-term signature; it is not a notarized or certified document. `IEvidenceTimestampProvider` is the extension point for an RFC 3161 timestamp and currently returns nothing without any network call.

---

### Module VII — VAT Deduction Support (Phase 3A)

#### UC-23: Payment Voucher Confirmation & VAT Method (Issue #105)
* **Why:** Article 26 of Decree 181/2025/NĐ-CP requires a non-cash payment voucher for purchases from 5,000,000 VND (VAT included) before input VAT can be deducted. `payment_method` only says what the seller wrote on the invoice; it is not proof of payment.
* **Actor:** `ADMIN`, `ACCOUNTANT` confirm; `OWNER` only views (`403` on save).
* **Statuses:** `UNVERIFIED` (default, nothing stored), `CONFIRMED_NON_CASH` (voucher number and payment date required, date not after today in Vietnam time), `CONFIRMED_CASH`. Only `INPUT` invoices that are not deleted and belong to the user's company can be confirmed.
* **One save, many invoices:** `PUT /invoices/payment-confirmations` takes 1–200 invoices, e.g. a same-day split. One invalid invoice rejects the whole request; nothing is saved.
* **History:** each change keeps the previous confirmation (soft-deleted) and writes one `PAYMENT_CONFIRM` audit row per invoice with the status before and after. Several payments or a mixed cash/transfer payment are recorded as one status per invoice with the details in the note.
* **No side effects:** confirming never changes `audit_status`, never re-runs the audit and never writes to `invoices`.
* **Invoice detail** shows "Hình thức ghi trên hóa đơn" (from the XML) and "Xác nhận của kế toán" separately. For `OWNER` with masking on, long digit runs (bank accounts, CCCD) in the voucher number and note are masked.
* **VAT method:** `companies.settings_json.vatMethod` is `DEDUCTION` or `DIRECT`. A company that has not chosen is treated as `DEDUCTION` and the settings page shows a reminder until an ADMIN saves a method. Existing company rows are not rewritten.

#### UC-24: VAT Deduction Estimate per Month / Quarter / Year (Issue #106)
* **Actor:** every role can view; `ADMIN` and `ACCOUNTANT` can confirm vouchers from the screen (`/vat-estimate`). Partner tax codes and names are masked for `OWNER` on the server.
* **Not a tax return:** the API and the screen always state that this is a review aid, list what is not covered (supplementary declarations, import VAT, apportionment between taxable and non-taxable activities, VAT reductions by resolution, investment projects, instalment purchases not yet due) and explain why the figures can differ from the Dashboard.
* **Period:** `year` + `periodType` (`MONTH` 1–12, `QUARTER` 1–4, `YEAR` without `period`) by `issue_date`. Amounts are `total_vat_vnd`; adjustment invoices keep their negative sign. Soft-deleted, `REPLACED` and `CANCELLED` invoices are left out.
* **Groups (each invoice in exactly one):**

| Group | Rule | Counted |
| :--- | :--- | :--- |
| Output | `OUTPUT`, not `INVALID` | Added |
| Output not valid | `OUTPUT` and `INVALID` | Count only |
| Eligible now | `INPUT` below the threshold and not in a same-day group | Deducted |
| Voucher confirmed | Needs a voucher and `CONFIRMED_NON_CASH` | Deducted |
| Pending | Needs a voucher and not confirmed, even if the invoice says `CK` | Shown apart |
| Excluded | Needs a voucher and `CONFIRMED_CASH`, or `INVALID` | Shown apart |
| Not evaluated | No VND amount, `PENDING_XML`, `MANUAL_REVIEW`, or `INPUT` issued before 2025-07-01 | Count only |

* "Needs a voucher" is the radar rule: one invoice at or above `cashlessThresholdVnd`, or a same-day group of one seller. In a group each invoice is judged on its own voucher.
* **Formula:** difference = output VAT − (eligible + confirmed) − VAT carried forward (optional input, not stored). Above 0: estimated payable; otherwise: credit carried forward. A second figure shows the result if every pending voucher were supplied. `WARNING` invoices are counted, and their number is shown for review.
* **`DIRECT` companies:** no deduction figures (`applicable: false`) and the screen explains why.
* **Screen:** period selector, carried-forward input, cards, tabs per group with server-side paging, and batch confirmation of pending invoices with the dialog of UC-23.

### Module VIII — Email Invoice Import (Phase 3B)

#### UC-25: Mailbox Settings (Issue #108)
* **Actors:** Admin only (`ACCOUNTANT` and `OWNER` get `403`).
* **Settings:** one active mailbox per company: IMAP host, port (default 993), username, password, folder (default `INBOX`), first day to read, sync interval (5–1440 minutes), automatic sync on/off (off by default).
* **Password:**
  * Encrypted with AES-256-GCM before it is stored. The key comes from `EMAIL_CREDENTIAL_KEY` and the encrypted value is bound to the company and the settings row, so it cannot be copied to another row.
  * Never returned by the API (only `hasPassword`), never written to `audit_logs` or application logs.
  * An empty password on update keeps the stored one. Changing the host, port or username requires the password again, also for the connection test, so a stored password is never sent to another server.
  * If the key is missing or invalid the system still starts; only this screen reports that it is not ready and refuses to store a password (`503 EMAIL_CREDENTIAL_KEY_NOT_CONFIGURED`). If the key changed, the screen asks for the password again (`409 EMAIL_SYNC_PASSWORD_REENTRY_REQUIRED`).
* **Connection test:** TLS from the first byte (no plain or STARTTLS mode, certificate errors are never ignored), host names resolving to loopback, private or link-local addresses are refused unless `EMAIL_SYNC_ALLOW_PRIVATE_HOSTS=true`, the folder is opened read-only. Failures are reported as wrong login, cannot connect, invalid certificate, folder not found or host not allowed.
* **Delete:** soft delete; the encrypted password is wiped and automatic sync is turned off.

#### UC-26: Email Sync Worker and History (Issue #109)
* **Actors:** `ADMIN` and `ACCOUNTANT` start a sync and read the history (menu *Hóa đơn từ email*); `OWNER` gets `403`. Only `ADMIN` edits the mailbox (UC-25).
* **Triggers:** "Đồng bộ ngay" queues a manual run (`202`); a scheduled run is queued every `intervalMinutes` for each enabled mailbox when the server sets `EMAIL_SYNC_ENABLED=true` (off by default). One run per mailbox at a time: a second request answers `409 EMAIL_SYNC_ALREADY_RUNNING`.
* **Reading:** the folder is opened read-only; nothing is deleted, moved or marked as read. Messages delivered on or after the configured first day are read, oldest UID first, at most `EMAIL_SYNC_MAX_MESSAGES_PER_RUN` (200) per run.
* **No duplicates:** each message is recorded once in `email_sync_messages` by mailbox, folder, `UIDVALIDITY` and UID, so a second run reads nothing again. When the server changes `UIDVALIDITY` the messages are read again, and the normal upload checks (same file hash, same invoice key) mark them as duplicates instead of creating invoices.
* **Attachments:** `.xml`, `.pdf` and `.zip` attachments (also inside forwarded messages) go through the same upload pipeline as a manual upload, as **input invoices** (`INPUT`), with all security checks (magic bytes, XXE, Zip Slip, Zip Bomb) and the full post-audit. Other attachments are counted as ignored. Messages larger than `EMAIL_SYNC_MAX_MESSAGE_MB` (25 MB) are recorded as `TOO_LARGE` without downloading them; messages nested too deeply or with more than 50 invoice files are rejected.
* **Results per message:** `IMPORTED`, `DUPLICATE`, `NO_ATTACHMENTS`, `REJECTED` (with the error code of the file), `TOO_LARGE`, or `FAILED` for a temporary error, retried by the next runs up to 3 attempts. A malicious file only rejects its own message; the worker keeps running.
* **Run status:** `SUCCEEDED`, `PARTIAL` (some files or messages rejected), `FAILED` (cannot log in or connect, or the connection dropped; the next run continues with the messages not recorded yet), `INTERRUPTED` (server restart). After a login failure scheduled runs pause until an admin saves the mailbox again. Consecutive failures double the waiting time, up to 16 intervals.
* **System account:** imported invoices are created by a per-company account "Đồng bộ email" (`ACCOUNTANT` role, `is_system_account = true`). It cannot log in or refresh a session, has no usable password and is hidden from user administration.
* **History screen:** list of runs (start time, manual or scheduled and who started it, status, counters) refreshing while a run is active; the details show each message with sender, subject, date, size, result and every file with a link to the imported invoice. Sender and subject are stored only to show this history.
* **Not included:** sender allowlist (every sender is accepted; the upload checks still apply), OAuth2 mailboxes, output invoices by email.
