using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EInvoiceAudit.Infrastructure.Persistence.Migrations
{
    public partial class UserSessionRevocationAndLoginThrottling : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "session_version",
                table: "users",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "sessions_revoked_at",
                table: "users",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "login_throttles",
                columns: table => new
                {
                    throttle_key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    failure_count = table.Column<int>(type: "integer", nullable: false),
                    window_started_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    locked_until = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_login_throttles", x => x.throttle_key);
                    table.CheckConstraint("ck_login_throttles_failure_count", "failure_count >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "ix_login_throttles_updated_at",
                table: "login_throttles",
                column: "updated_at");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "login_throttles");

            migrationBuilder.DropColumn(
                name: "session_version",
                table: "users");

            migrationBuilder.DropColumn(
                name: "sessions_revoked_at",
                table: "users");
        }
    }
}
