using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EInvoiceAudit.Infrastructure.Persistence.Migrations
{
    public partial class InvoiceVndConvertedTotals : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<decimal>(
                name: "exchange_rate",
                table: "invoices",
                type: "numeric(18,4)",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,4)",
                oldDefaultValue: 1.0000m);

            migrationBuilder.AddColumn<decimal>(
                name: "total_amount_vnd",
                table: "invoices",
                type: "numeric(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "total_before_tax_vnd",
                table: "invoices",
                type: "numeric(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "total_discount_vnd",
                table: "invoices",
                type: "numeric(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "total_vat_vnd",
                table: "invoices",
                type: "numeric(18,2)",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE invoices
                SET currency_code = CASE
                    WHEN btrim(coalesce(currency_code, '')) = '' THEN 'VND'
                    WHEN upper(btrim(currency_code)) IN ('VND', 'VNĐ', 'Đ', 'ĐỒNG') THEN 'VND'
                    ELSE upper(btrim(currency_code))
                END;
                """);

            migrationBuilder.Sql("""
                UPDATE invoices
                SET exchange_rate = NULL
                WHERE currency_code <> 'VND' AND exchange_rate = 1;
                """);

            migrationBuilder.Sql("""
                UPDATE invoices
                SET exchange_rate = 1
                WHERE currency_code = 'VND' AND (exchange_rate IS NULL OR exchange_rate <= 0);
                """);

            migrationBuilder.Sql("""
                UPDATE invoices
                SET total_before_tax_vnd = total_before_tax,
                    total_discount_vnd = total_discount,
                    total_vat_vnd = total_vat,
                    total_amount_vnd = total_amount
                WHERE currency_code = 'VND';
                """);

            migrationBuilder.Sql("""
                UPDATE invoices
                SET total_before_tax_vnd = round(total_before_tax * exchange_rate, 0),
                    total_discount_vnd = round(total_discount * exchange_rate, 0),
                    total_vat_vnd = round(total_vat * exchange_rate, 0),
                    total_amount_vnd = round(total_amount * exchange_rate, 0)
                WHERE currency_code <> 'VND' AND exchange_rate > 0;
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE invoices SET exchange_rate = 1 WHERE exchange_rate IS NULL;");

            migrationBuilder.DropColumn(
                name: "total_amount_vnd",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "total_before_tax_vnd",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "total_discount_vnd",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "total_vat_vnd",
                table: "invoices");

            migrationBuilder.AlterColumn<decimal>(
                name: "exchange_rate",
                table: "invoices",
                type: "numeric(18,4)",
                nullable: false,
                defaultValue: 1.0000m,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,4)",
                oldNullable: true);
        }
    }
}
