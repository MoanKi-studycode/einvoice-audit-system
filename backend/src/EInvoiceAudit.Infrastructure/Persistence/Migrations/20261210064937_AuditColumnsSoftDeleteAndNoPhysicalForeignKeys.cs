using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EInvoiceAudit.Infrastructure.Persistence.Migrations
{
    public partial class AuditColumnsSoftDeleteAndNoPhysicalForeignKeys : Migration
    {
        private static readonly (string Name, string Table, string Column, string PrincipalTable, string OnDelete)[] LegacyForeignKeys =
        {
            ("fk_audit_checks_invoices_invoice_id", "audit_checks", "invoice_id", "invoices", "CASCADE"),
            ("fk_invoice_files_invoices_invoice_id", "invoice_files", "invoice_id", "invoices", "CASCADE"),
            ("fk_invoice_files_users_uploaded_by", "invoice_files", "uploaded_by", "users", "RESTRICT"),
            ("fk_invoice_items_invoices_invoice_id", "invoice_items", "invoice_id", "invoices", "CASCADE"),
            ("fk_invoices_companies_company_id", "invoices", "company_id", "companies", "RESTRICT"),
            ("fk_invoices_users_deleted_by", "invoices", "deleted_by", "users", "RESTRICT"),
            ("fk_reconciliation_sessions_companies_company_id", "reconciliation_sessions", "company_id", "companies", "RESTRICT"),
            ("fk_reconciliation_sessions_users_created_by", "reconciliation_sessions", "created_by", "users", "RESTRICT"),
            ("fk_users_companies_company_id", "users", "company_id", "companies", "RESTRICT"),
        };

        private static readonly string[] AuditedTables =
        {
            "users",
            "reconciliation_sessions",
            "partner_tax_cache",
            "invoice_items",
            "invoice_files",
            "audit_checks",
            "companies",
            "invoices",
        };

        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var foreignKey in LegacyForeignKeys)
            {
                migrationBuilder.DropForeignKey(name: foreignKey.Name, table: foreignKey.Table);
            }

            migrationBuilder.DropIndex(name: "ux_users_email", table: "users");
            migrationBuilder.DropIndex(name: "ix_invoices_company_date_status", table: "invoices");
            migrationBuilder.DropIndex(name: "ux_invoices_unique_active", table: "invoices");
            migrationBuilder.DropIndex(name: "ix_invoice_items_invoice_id", table: "invoice_items");
            migrationBuilder.DropIndex(name: "ix_invoice_items_price_history", table: "invoice_items");
            migrationBuilder.DropIndex(name: "ux_invoice_files_invoice_object_key", table: "invoice_files");
            migrationBuilder.DropIndex(name: "ix_audit_checks_invoice_id", table: "audit_checks");

            migrationBuilder.RenameColumn(name: "is_deleted", table: "invoices", newName: "deleted");
            migrationBuilder.RenameColumn(name: "created_at", table: "invoices", newName: "created_date");
            migrationBuilder.RenameColumn(name: "updated_at", table: "invoices", newName: "updated_date");
            migrationBuilder.RenameColumn(name: "created_at", table: "companies", newName: "created_date");
            migrationBuilder.RenameColumn(name: "updated_at", table: "companies", newName: "updated_date");
            migrationBuilder.RenameColumn(name: "created_at", table: "users", newName: "created_date");
            migrationBuilder.RenameColumn(name: "created_at", table: "reconciliation_sessions", newName: "created_date");

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "updated_date",
                table: "invoices",
                type: "timestamptz",
                nullable: true,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamptz",
                oldDefaultValueSql: "NOW()");

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "updated_date",
                table: "companies",
                type: "timestamptz",
                nullable: true,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamptz",
                oldDefaultValueSql: "NOW()");

            foreach (var table in AuditedTables)
            {
                AddMissingAuditColumns(migrationBuilder, table);
            }

            migrationBuilder.AddColumn<int>(
                name: "run_no",
                table: "audit_checks",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.Sql(@"
UPDATE invoice_items AS item
SET created_date = invoice.created_date
FROM invoices AS invoice
WHERE invoice.id = item.invoice_id;

UPDATE audit_checks SET created_date = checked_at;

UPDATE invoice_files SET created_date = uploaded_at, created_user = uploaded_by;

UPDATE reconciliation_sessions SET created_user = created_by;

UPDATE partner_tax_cache SET created_date = fetched_at;

UPDATE invoices AS invoice
SET created_user = first_file.uploaded_by
FROM (
    SELECT DISTINCT ON (invoice_id) invoice_id, uploaded_by
    FROM invoice_files
    ORDER BY invoice_id, uploaded_at, id
) AS first_file
WHERE first_file.invoice_id = invoice.id;

UPDATE invoices
SET updated_user = deleted_by
WHERE deleted = TRUE AND deleted_by IS NOT NULL;

UPDATE audit_checks AS check_row
SET deleted = TRUE, updated_date = NOW()
FROM (
    SELECT id, ROW_NUMBER() OVER (PARTITION BY invoice_id, check_code ORDER BY checked_at DESC, id DESC) AS position
    FROM audit_checks
) AS ranked
WHERE ranked.id = check_row.id AND ranked.position > 1;
");

            migrationBuilder.CreateIndex(
                name: "ux_users_email",
                table: "users",
                columns: new[] { "email" },
                unique: true,
                filter: "deleted = FALSE");

            migrationBuilder.CreateIndex(
                name: "ix_invoices_company_date_status",
                table: "invoices",
                columns: new[] { "company_id", "direction", "issue_date", "audit_status" },
                descending: new[] { false, false, true, false },
                filter: "deleted = FALSE");

            migrationBuilder.CreateIndex(
                name: "ux_invoices_unique_active",
                table: "invoices",
                columns: new[] { "company_id", "seller_tax_code", "template_code", "serial_code", "invoice_number" },
                unique: true,
                filter: "deleted = FALSE");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_items_invoice_line_active",
                table: "invoice_items",
                columns: new[] { "invoice_id", "line_no" },
                filter: "deleted = FALSE");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_items_price_history",
                table: "invoice_items",
                columns: new[] { "item_name", "invoice_id" },
                filter: "deleted = FALSE");

            migrationBuilder.CreateIndex(
                name: "ux_invoice_files_invoice_object_key",
                table: "invoice_files",
                columns: new[] { "invoice_id", "object_key" },
                unique: true,
                filter: "deleted = FALSE");

            migrationBuilder.CreateIndex(
                name: "ix_audit_checks_invoice_run_no",
                table: "audit_checks",
                columns: new[] { "invoice_id", "run_no" });

            migrationBuilder.CreateIndex(
                name: "ux_audit_checks_invoice_check_code_active",
                table: "audit_checks",
                columns: new[] { "invoice_id", "check_code" },
                unique: true,
                filter: "deleted = FALSE");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM audit_checks WHERE deleted)
        OR EXISTS (SELECT 1 FROM invoice_items WHERE deleted)
        OR EXISTS (SELECT 1 FROM invoice_files WHERE deleted)
        OR EXISTS (SELECT 1 FROM users WHERE deleted)
        OR EXISTS (SELECT 1 FROM companies WHERE deleted)
        OR EXISTS (SELECT 1 FROM reconciliation_sessions WHERE deleted)
        OR EXISTS (SELECT 1 FROM partner_tax_cache WHERE deleted) THEN
        RAISE EXCEPTION 'Rollback blocked: soft-deleted history exists outside invoices and would be lost or duplicated by the legacy schema. Archive it before downgrading.';
    END IF;
END $$;
");

            migrationBuilder.DropIndex(name: "ux_audit_checks_invoice_check_code_active", table: "audit_checks");
            migrationBuilder.DropIndex(name: "ix_audit_checks_invoice_run_no", table: "audit_checks");
            migrationBuilder.DropIndex(name: "ux_invoice_files_invoice_object_key", table: "invoice_files");
            migrationBuilder.DropIndex(name: "ix_invoice_items_price_history", table: "invoice_items");
            migrationBuilder.DropIndex(name: "ix_invoice_items_invoice_line_active", table: "invoice_items");
            migrationBuilder.DropIndex(name: "ux_invoices_unique_active", table: "invoices");
            migrationBuilder.DropIndex(name: "ix_invoices_company_date_status", table: "invoices");
            migrationBuilder.DropIndex(name: "ux_users_email", table: "users");

            migrationBuilder.DropColumn(name: "run_no", table: "audit_checks");

            foreach (var table in AuditedTables)
            {
                DropAddedAuditColumns(migrationBuilder, table);
            }

            migrationBuilder.Sql("UPDATE invoices SET updated_date = created_date WHERE updated_date IS NULL;");
            migrationBuilder.Sql("UPDATE companies SET updated_date = created_date WHERE updated_date IS NULL;");

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "updated_date",
                table: "invoices",
                type: "timestamptz",
                nullable: false,
                defaultValueSql: "NOW()",
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamptz",
                oldNullable: true);

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "updated_date",
                table: "companies",
                type: "timestamptz",
                nullable: false,
                defaultValueSql: "NOW()",
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamptz",
                oldNullable: true);

            migrationBuilder.RenameColumn(name: "created_date", table: "reconciliation_sessions", newName: "created_at");
            migrationBuilder.RenameColumn(name: "created_date", table: "users", newName: "created_at");
            migrationBuilder.RenameColumn(name: "updated_date", table: "companies", newName: "updated_at");
            migrationBuilder.RenameColumn(name: "created_date", table: "companies", newName: "created_at");
            migrationBuilder.RenameColumn(name: "updated_date", table: "invoices", newName: "updated_at");
            migrationBuilder.RenameColumn(name: "created_date", table: "invoices", newName: "created_at");
            migrationBuilder.RenameColumn(name: "deleted", table: "invoices", newName: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ux_users_email",
                table: "users",
                columns: new[] { "email" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_invoices_company_date_status",
                table: "invoices",
                columns: new[] { "company_id", "direction", "issue_date", "audit_status" },
                descending: new[] { false, false, true, false },
                filter: "is_deleted = FALSE");

            migrationBuilder.CreateIndex(
                name: "ux_invoices_unique_active",
                table: "invoices",
                columns: new[] { "company_id", "seller_tax_code", "template_code", "serial_code", "invoice_number" },
                unique: true,
                filter: "is_deleted = FALSE");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_items_invoice_id",
                table: "invoice_items",
                columns: new[] { "invoice_id" });

            migrationBuilder.CreateIndex(
                name: "ix_invoice_items_price_history",
                table: "invoice_items",
                columns: new[] { "item_name", "invoice_id" });

            migrationBuilder.CreateIndex(
                name: "ux_invoice_files_invoice_object_key",
                table: "invoice_files",
                columns: new[] { "invoice_id", "object_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_audit_checks_invoice_id",
                table: "audit_checks",
                columns: new[] { "invoice_id" });

            foreach (var foreignKey in LegacyForeignKeys)
            {
                migrationBuilder.Sql(
                    $"ALTER TABLE {foreignKey.Table} ADD CONSTRAINT {foreignKey.Name} " +
                    $"FOREIGN KEY ({foreignKey.Column}) REFERENCES {foreignKey.PrincipalTable} (id) ON DELETE {foreignKey.OnDelete};");
            }
        }

        private static void AddMissingAuditColumns(MigrationBuilder migrationBuilder, string table)
        {
            if (table != "invoices")
            {
                migrationBuilder.AddColumn<bool>(
                    name: "deleted",
                    table: table,
                    type: "boolean",
                    nullable: false,
                    defaultValue: false);
            }

            if (table is not ("users" or "reconciliation_sessions" or "companies" or "invoices"))
            {
                migrationBuilder.AddColumn<DateTimeOffset>(
                    name: "created_date",
                    table: table,
                    type: "timestamptz",
                    nullable: false,
                    defaultValueSql: "NOW()");
            }

            migrationBuilder.AddColumn<Guid>(
                name: "created_user",
                table: table,
                type: "uuid",
                nullable: true);

            if (table is not ("companies" or "invoices"))
            {
                migrationBuilder.AddColumn<DateTimeOffset>(
                    name: "updated_date",
                    table: table,
                    type: "timestamptz",
                    nullable: true);
            }

            migrationBuilder.AddColumn<Guid>(
                name: "updated_user",
                table: table,
                type: "uuid",
                nullable: true);
        }

        private static void DropAddedAuditColumns(MigrationBuilder migrationBuilder, string table)
        {
            if (table != "invoices")
            {
                migrationBuilder.DropColumn(name: "deleted", table: table);
            }

            if (table is not ("users" or "reconciliation_sessions" or "companies" or "invoices"))
            {
                migrationBuilder.DropColumn(name: "created_date", table: table);
            }

            migrationBuilder.DropColumn(name: "created_user", table: table);

            if (table is not ("companies" or "invoices"))
            {
                migrationBuilder.DropColumn(name: "updated_date", table: table);
            }

            migrationBuilder.DropColumn(name: "updated_user", table: table);
        }
    }
}
