using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EInvoiceAudit.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowReuploadAfterSoftDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_invoice_files_invoice_id",
                table: "invoice_files");

            migrationBuilder.DropIndex(
                name: "ux_invoice_files_object_key",
                table: "invoice_files");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_files_object_key",
                table: "invoice_files",
                column: "object_key");

            migrationBuilder.CreateIndex(
                name: "ux_invoice_files_invoice_object_key",
                table: "invoice_files",
                columns: new[] { "invoice_id", "object_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_invoice_files_object_key",
                table: "invoice_files");

            migrationBuilder.DropIndex(
                name: "ux_invoice_files_invoice_object_key",
                table: "invoice_files");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_files_invoice_id",
                table: "invoice_files",
                column: "invoice_id");

            migrationBuilder.CreateIndex(
                name: "ux_invoice_files_object_key",
                table: "invoice_files",
                column: "object_key",
                unique: true);
        }
    }
}
