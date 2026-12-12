using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EInvoiceAudit.Infrastructure.Persistence.Migrations
{
    public partial class RefreshTokenReuseGraceWindow : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "consumer_fingerprint",
                table: "revoked_refresh_tokens",
                type: "character(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "replaced_by_jti",
                table: "revoked_refresh_tokens",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "replacement_expires_at",
                table: "revoked_refresh_tokens",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "replacement_issued_at",
                table: "revoked_refresh_tokens",
                type: "timestamptz",
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "consumer_fingerprint",
                table: "revoked_refresh_tokens");

            migrationBuilder.DropColumn(
                name: "replaced_by_jti",
                table: "revoked_refresh_tokens");

            migrationBuilder.DropColumn(
                name: "replacement_expires_at",
                table: "revoked_refresh_tokens");

            migrationBuilder.DropColumn(
                name: "replacement_issued_at",
                table: "revoked_refresh_tokens");
        }
    }
}
