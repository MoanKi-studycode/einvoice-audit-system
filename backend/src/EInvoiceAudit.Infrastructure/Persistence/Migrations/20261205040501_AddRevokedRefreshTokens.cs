using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EInvoiceAudit.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRevokedRefreshTokens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "revoked_refresh_tokens",
                columns: table => new
                {
                    jti = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_revoked_refresh_tokens", x => x.jti);
                });

            migrationBuilder.CreateIndex(
                name: "ix_revoked_refresh_tokens_expires_at",
                table: "revoked_refresh_tokens",
                column: "expires_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "revoked_refresh_tokens");
        }
    }
}
