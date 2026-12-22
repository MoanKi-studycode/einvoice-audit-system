using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EInvoiceAudit.Infrastructure.Persistence.Migrations
{
    public partial class EmailSyncWorker : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_email_sync_logs_counters",
                table: "email_sync_logs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_email_sync_logs_status",
                table: "email_sync_logs");

            migrationBuilder.AddColumn<bool>(
                name: "is_system_account",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "files_ignored",
                table: "email_sync_logs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "messages_without_attachments",
                table: "email_sync_logs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "email_sync_logs",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.CreateTable(
                name: "email_sync_messages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    config_id = table.Column<Guid>(type: "uuid", nullable: false),
                    log_id = table.Column<Guid>(type: "uuid", nullable: false),
                    folder = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    uid_validity = table.Column<long>(type: "bigint", nullable: false),
                    uid = table.Column<long>(type: "bigint", nullable: false),
                    message_id = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    sender = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    subject = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    files_imported = table.Column<int>(type: "integer", nullable: false),
                    files_duplicate = table.Column<int>(type: "integer", nullable: false),
                    files_rejected = table.Column<int>(type: "integer", nullable: false),
                    files_ignored = table.Column<int>(type: "integer", nullable: false),
                    result_json = table.Column<string>(type: "jsonb", nullable: true),
                    deleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    created_date = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()"),
                    created_user = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_date = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    updated_user = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_email_sync_messages", x => x.id);
                    table.CheckConstraint("ck_email_sync_messages_counters", "attempts >= 0 AND files_imported >= 0 AND files_duplicate >= 0 AND files_rejected >= 0 AND files_ignored >= 0 AND size_bytes >= 0");
                    table.CheckConstraint("ck_email_sync_messages_status", "status IN ('IMPORTED', 'DUPLICATE', 'NO_ATTACHMENTS', 'REJECTED', 'TOO_LARGE', 'FAILED')");
                    table.ForeignKey(
                        name: "fk_email_sync_messages_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_email_sync_messages_email_sync_configs_config_id",
                        column: x => x.config_id,
                        principalTable: "email_sync_configs",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_email_sync_messages_email_sync_logs_log_id",
                        column: x => x.log_id,
                        principalTable: "email_sync_logs",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "ux_email_sync_logs_config_open",
                table: "email_sync_logs",
                column: "config_id",
                unique: true,
                filter: "status IN ('QUEUED', 'RUNNING') AND deleted = FALSE");

            migrationBuilder.AddCheckConstraint(
                name: "ck_email_sync_logs_counters",
                table: "email_sync_logs",
                sql: "messages_scanned >= 0 AND files_imported >= 0 AND files_duplicate >= 0 AND files_rejected >= 0 AND messages_failed >= 0 AND messages_without_attachments >= 0 AND files_ignored >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_email_sync_logs_status",
                table: "email_sync_logs",
                sql: "status IN ('QUEUED', 'RUNNING', 'SUCCEEDED', 'PARTIAL', 'FAILED', 'INTERRUPTED')");

            migrationBuilder.CreateIndex(
                name: "ix_email_sync_messages_company_id",
                table: "email_sync_messages",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_email_sync_messages_log_id",
                table: "email_sync_messages",
                column: "log_id");

            migrationBuilder.CreateIndex(
                name: "ix_email_sync_messages_message_id",
                table: "email_sync_messages",
                column: "message_id");

            migrationBuilder.CreateIndex(
                name: "ux_email_sync_messages_key",
                table: "email_sync_messages",
                columns: new[] { "config_id", "folder", "uid_validity", "uid" },
                unique: true,
                filter: "deleted = FALSE");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "email_sync_messages");

            migrationBuilder.DropIndex(
                name: "ux_email_sync_logs_config_open",
                table: "email_sync_logs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_email_sync_logs_counters",
                table: "email_sync_logs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_email_sync_logs_status",
                table: "email_sync_logs");

            migrationBuilder.DropColumn(
                name: "is_system_account",
                table: "users");

            migrationBuilder.DropColumn(
                name: "files_ignored",
                table: "email_sync_logs");

            migrationBuilder.DropColumn(
                name: "messages_without_attachments",
                table: "email_sync_logs");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "email_sync_logs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_email_sync_logs_counters",
                table: "email_sync_logs",
                sql: "messages_scanned >= 0 AND files_imported >= 0 AND files_duplicate >= 0 AND files_rejected >= 0 AND messages_failed >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_email_sync_logs_status",
                table: "email_sync_logs",
                sql: "status IN ('RUNNING', 'SUCCEEDED', 'PARTIAL', 'FAILED', 'INTERRUPTED')");
        }
    }
}
