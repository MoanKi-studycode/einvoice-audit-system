using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EInvoiceAudit.Infrastructure.Persistence.Migrations
{
    public partial class InvoiceAccentInsensitiveSearchText : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,")
                .Annotation("Npgsql:PostgresExtension:pgcrypto", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:pgcrypto", ",,");

            migrationBuilder.AddColumn<string>(
                name: "search_text",
                table: "invoices",
                type: "text",
                nullable: false,
                computedColumnSql: "lower(translate(normalize(seller_tax_code || ' ' || seller_name || ' ' || coalesce(buyer_tax_code, '') || ' ' || coalesce(buyer_name, '') || ' ' || invoice_number || ' ' || serial_code || ' ' || coalesce(mccqt, '') || ' ' || coalesce(lookup_code, ''), NFC), 'àÀáÁảẢãÃạẠăĂằẰắẮẳẲẵẴặẶâÂầẦấẤẩẨẫẪậẬèÈéÉẻẺẽẼẹẸêÊềỀếẾểỂễỄệỆìÌíÍỉỈĩĨịỊòÒóÓỏỎõÕọỌôÔồỒốỐổỔỗỖộỘơƠờỜớỚởỞỡỠợỢùÙúÚủỦũŨụỤưƯừỪứỨửỬữỮựỰỳỲýÝỷỶỹỸỵỴđĐ', 'aAaAaAaAaAaAaAaAaAaAaAaAaAaAaAaAaAeEeEeEeEeEeEeEeEeEeEeEiIiIiIiIiIoOoOoOoOoOoOoOoOoOoOoOoOoOoOoOoOoOuUuUuUuUuUuUuUuUuUuUuUyYyYyYyYyYdD'))",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "ix_invoices_search_text_trgm",
                table: "invoices",
                column: "search_text")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_invoices_search_text_trgm",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "search_text",
                table: "invoices");

            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:pgcrypto", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:pg_trgm", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:pgcrypto", ",,");
        }
    }
}
