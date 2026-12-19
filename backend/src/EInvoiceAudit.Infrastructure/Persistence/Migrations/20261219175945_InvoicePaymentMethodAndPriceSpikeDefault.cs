using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EInvoiceAudit.Infrastructure.Persistence.Migrations
{
    public partial class InvoicePaymentMethodAndPriceSpikeDefault : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "payment_method",
                table: "invoices",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "settings_json",
                table: "companies",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'{\"roundingTolerance\": 1, \"priceSpikeThresholdPct\": 30, \"certExpiryAlertDays\": [30, 14, 7]}'::jsonb",
                oldClrType: typeof(string),
                oldType: "jsonb",
                oldDefaultValueSql: "'{\"roundingTolerance\": 1, \"priceSpikeThresholdPct\": 15, \"certExpiryAlertDays\": [30, 14, 7]}'::jsonb");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "payment_method",
                table: "invoices");

            migrationBuilder.AlterColumn<string>(
                name: "settings_json",
                table: "companies",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'{\"roundingTolerance\": 1, \"priceSpikeThresholdPct\": 15, \"certExpiryAlertDays\": [30, 14, 7]}'::jsonb",
                oldClrType: typeof(string),
                oldType: "jsonb",
                oldDefaultValueSql: "'{\"roundingTolerance\": 1, \"priceSpikeThresholdPct\": 30, \"certExpiryAlertDays\": [30, 14, 7]}'::jsonb");
        }
    }
}
