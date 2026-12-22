using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EInvoiceAudit.Infrastructure.Persistence.Migrations
{
    public partial class EmailSyncConfig : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "email_sync_configs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    host = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    port = table.Column<int>(type: "integer", nullable: false, defaultValue: 993),
                    username = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    password_ciphertext = table.Column<string>(type: "text", nullable: true),
                    password_key_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    folder = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, defaultValue: "INBOX"),
                    sync_from_date = table.Column<DateOnly>(type: "date", nullable: false),
                    interval_minutes = table.Column<int>(type: "integer", nullable: false, defaultValue: 30),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    deleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    created_date = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()"),
                    created_user = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_date = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    updated_user = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_email_sync_configs", x => x.id);
                    table.CheckConstraint("ck_email_sync_configs_interval_minutes", "interval_minutes BETWEEN 5 AND 1440");
                    table.CheckConstraint("ck_email_sync_configs_password_key", "(password_ciphertext IS NULL) = (password_key_id IS NULL)");
                    table.CheckConstraint("ck_email_sync_configs_port", "port BETWEEN 1 AND 65535");
                    table.ForeignKey(
                        name: "fk_email_sync_configs_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "email_sync_logs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    config_id = table.Column<Guid>(type: "uuid", nullable: false),
                    trigger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    messages_scanned = table.Column<int>(type: "integer", nullable: false),
                    files_imported = table.Column<int>(type: "integer", nullable: false),
                    files_duplicate = table.Column<int>(type: "integer", nullable: false),
                    files_rejected = table.Column<int>(type: "integer", nullable: false),
                    messages_failed = table.Column<int>(type: "integer", nullable: false),
                    error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    deleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    created_date = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()"),
                    created_user = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_date = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    updated_user = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_email_sync_logs", x => x.id);
                    table.CheckConstraint("ck_email_sync_logs_counters", "messages_scanned >= 0 AND files_imported >= 0 AND files_duplicate >= 0 AND files_rejected >= 0 AND messages_failed >= 0");
                    table.CheckConstraint("ck_email_sync_logs_status", "status IN ('RUNNING', 'SUCCEEDED', 'PARTIAL', 'FAILED', 'INTERRUPTED')");
                    table.CheckConstraint("ck_email_sync_logs_trigger", "trigger IN ('SCHEDULED', 'MANUAL')");
                    table.ForeignKey(
                        name: "fk_email_sync_logs_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_email_sync_logs_email_sync_configs_config_id",
                        column: x => x.config_id,
                        principalTable: "email_sync_configs",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "ux_email_sync_configs_company_active",
                table: "email_sync_configs",
                column: "company_id",
                unique: true,
                filter: "deleted = FALSE");

            migrationBuilder.CreateIndex(
                name: "ix_email_sync_logs_company_started_at",
                table: "email_sync_logs",
                columns: new[] { "company_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_email_sync_logs_config_id",
                table: "email_sync_logs",
                column: "config_id");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "email_sync_logs");

            migrationBuilder.DropTable(
                name: "email_sync_configs");
        }
    }
}
