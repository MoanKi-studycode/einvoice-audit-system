using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace EInvoiceAudit.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:pgcrypto", ",,");

            migrationBuilder.CreateTable(
                name: "audit_logs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    action = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    entity_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    entity_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    payload_json = table.Column<string>(type: "jsonb", nullable: true),
                    ip_address = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_logs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "companies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    tax_code = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    legacy_tax_code = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                    address = table.Column<string>(type: "text", nullable: true),
                    settings_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{\"roundingTolerance\": 1, \"priceSpikeThresholdPct\": 15, \"certExpiryAlertDays\": [30, 14, 7]}'::jsonb"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_companies", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "partner_tax_cache",
                columns: table => new
                {
                    tax_code = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    legal_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    address = table.Column<string>(type: "text", nullable: true),
                    raw_response_json = table.Column<string>(type: "jsonb", nullable: true),
                    fetched_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_tax_cache", x => x.tax_code);
                });

            migrationBuilder.CreateTable(
                name: "users",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    password_hash = table.Column<string>(type: "text", nullable: false),
                    full_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_users", x => x.id);
                    table.CheckConstraint("ck_users_role", "role IN ('ADMIN', 'ACCOUNTANT', 'OWNER')");
                    table.ForeignKey(
                        name: "fk_users_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "invoices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    direction = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    invoice_type = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    template_code = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    serial_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    invoice_number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    issue_date = table.Column<DateOnly>(type: "date", nullable: false),
                    signing_time = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    mccqt = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    lookup_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    seller_tax_code = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    seller_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    seller_address = table.Column<string>(type: "text", nullable: true),
                    seller_bank_account = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    buyer_tax_code = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                    buyer_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    buyer_address = table.Column<string>(type: "text", nullable: true),
                    currency_code = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false, defaultValue: "VND"),
                    exchange_rate = table.Column<decimal>(type: "numeric(18,4)", nullable: false, defaultValue: 1.0000m),
                    total_before_tax = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m),
                    total_discount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m),
                    total_vat = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m),
                    total_amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m),
                    lifecycle_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "ORIGINAL"),
                    related_invoice_ref = table.Column<string>(type: "jsonb", nullable: true),
                    audit_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    deleted_reason = table.Column<string>(type: "text", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invoices", x => x.id);
                    table.CheckConstraint("ck_invoices_audit_status", "audit_status IN ('VERIFIED', 'PENDING_XML', 'WARNING', 'INVALID', 'MANUAL_REVIEW')");
                    table.CheckConstraint("ck_invoices_direction", "direction IN ('INPUT', 'OUTPUT')");
                    table.CheckConstraint("ck_invoices_lifecycle_status", "lifecycle_status IN ('ORIGINAL', 'REPLACED', 'ADJUSTED', 'CANCELLED')");
                    table.ForeignKey(
                        name: "fk_invoices_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_invoices_users_deleted_by",
                        column: x => x.deleted_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reconciliation_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_format = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    direction = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    period_from = table.Column<DateOnly>(type: "date", nullable: false),
                    period_to = table.Column<DateOnly>(type: "date", nullable: false),
                    summary_json = table.Column<string>(type: "jsonb", nullable: false),
                    details_json = table.Column<string>(type: "jsonb", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reconciliation_sessions", x => x.id);
                    table.CheckConstraint("ck_reconciliation_sessions_direction", "direction IN ('INPUT', 'OUTPUT')");
                    table.CheckConstraint("ck_reconciliation_sessions_source_format", "source_format IN ('GDT_EXCEL', 'GDT_ZIP_XML')");
                    table.ForeignKey(
                        name: "fk_reconciliation_sessions_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reconciliation_sessions_users_created_by",
                        column: x => x.created_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "audit_checks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    check_code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    status = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: false),
                    message = table.Column<string>(type: "text", nullable: false),
                    details_json = table.Column<string>(type: "jsonb", nullable: true),
                    checked_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_checks", x => x.id);
                    table.CheckConstraint("ck_audit_checks_check_code", "check_code IN ('SIGNATURE', 'SIGNING_TIME', 'CA_CHAIN', 'MATH', 'TAX_CODE', 'PDF_CROSSCHECK')");
                    table.CheckConstraint("ck_audit_checks_status", "status IN ('PASS', 'WARNING', 'FAIL', 'UNVERIFIED_EXTERNAL')");
                    table.ForeignKey(
                        name: "fk_audit_checks_invoices_invoice_id",
                        column: x => x.invoice_id,
                        principalTable: "invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "invoice_files",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_type = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    original_filename = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    object_key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    sha256_hash = table.Column<string>(type: "char(64)", nullable: false),
                    file_size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    uploaded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    uploaded_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invoice_files", x => x.id);
                    table.CheckConstraint("ck_invoice_files_file_type", "file_type IN ('XML', 'PDF')");
                    table.ForeignKey(
                        name: "fk_invoice_files_invoices_invoice_id",
                        column: x => x.invoice_id,
                        principalTable: "invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_invoice_files_users_uploaded_by",
                        column: x => x.uploaded_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "invoice_items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    item_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    item_name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    unit = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", nullable: false, defaultValue: 0m),
                    unit_price = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m),
                    discount_amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m),
                    vat_rate = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    vat_amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m),
                    line_total = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invoice_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_invoice_items_invoices_invoice_id",
                        column: x => x.invoice_id,
                        principalTable: "invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_audit_checks_invoice_id",
                table: "audit_checks",
                column: "invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_audit_logs_company_time",
                table: "audit_logs",
                columns: new[] { "company_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_invoice_files_invoice_id",
                table: "invoice_files",
                column: "invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_files_sha256",
                table: "invoice_files",
                column: "sha256_hash");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_files_uploaded_by",
                table: "invoice_files",
                column: "uploaded_by");

            migrationBuilder.CreateIndex(
                name: "ux_invoice_files_object_key",
                table: "invoice_files",
                column: "object_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_invoice_items_invoice_id",
                table: "invoice_items",
                column: "invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_items_price_history",
                table: "invoice_items",
                columns: new[] { "item_name", "invoice_id" });

            migrationBuilder.CreateIndex(
                name: "ix_invoices_company_date_status",
                table: "invoices",
                columns: new[] { "company_id", "direction", "issue_date", "audit_status" },
                descending: new[] { false, false, true, false },
                filter: "is_deleted = FALSE");

            migrationBuilder.CreateIndex(
                name: "ix_invoices_deleted_by",
                table: "invoices",
                column: "deleted_by");

            migrationBuilder.CreateIndex(
                name: "ux_invoices_unique_active",
                table: "invoices",
                columns: new[] { "company_id", "seller_tax_code", "template_code", "serial_code", "invoice_number" },
                unique: true,
                filter: "is_deleted = FALSE");

            migrationBuilder.CreateIndex(
                name: "ix_reconciliation_sessions_company_id",
                table: "reconciliation_sessions",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_reconciliation_sessions_created_by",
                table: "reconciliation_sessions",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_users_company_id",
                table: "users",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ux_users_email",
                table: "users",
                column: "email",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "audit_checks");

            migrationBuilder.DropTable(
                name: "audit_logs");

            migrationBuilder.DropTable(
                name: "invoice_files");

            migrationBuilder.DropTable(
                name: "invoice_items");

            migrationBuilder.DropTable(
                name: "partner_tax_cache");

            migrationBuilder.DropTable(
                name: "reconciliation_sessions");

            migrationBuilder.DropTable(
                name: "invoices");

            migrationBuilder.DropTable(
                name: "users");

            migrationBuilder.DropTable(
                name: "companies");
        }
    }
}
