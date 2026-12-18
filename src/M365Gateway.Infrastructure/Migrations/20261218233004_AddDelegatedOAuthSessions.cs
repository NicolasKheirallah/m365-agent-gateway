using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace M365Gateway.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDelegatedOAuthSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "LastRefreshedAt",
                table: "DelegatedSessions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MsalAccountId",
                table: "DelegatedSessions",
                type: "TEXT",
                maxLength: 256,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProtectedTokenCache",
                table: "DelegatedSessions",
                type: "TEXT",
                maxLength: 100000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "RevokeReason",
                table: "DelegatedSessions",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RevokedBy",
                table: "DelegatedSessions",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DelegatedOAuthRequests",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    AgentId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ConnectionId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    TenantId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    RequestedPermissionsJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    ProtectedPkceVerifier = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpiresAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ConsumedAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DelegatedOAuthRequests", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DelegatedSessions_AgentId_ExpiresAt",
                table: "DelegatedSessions",
                columns: new[] { "AgentId", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_DelegatedOAuthRequests_ExpiresAt",
                table: "DelegatedOAuthRequests",
                column: "ExpiresAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DelegatedOAuthRequests");

            migrationBuilder.DropIndex(
                name: "IX_DelegatedSessions_AgentId_ExpiresAt",
                table: "DelegatedSessions");

            migrationBuilder.DropColumn(
                name: "LastRefreshedAt",
                table: "DelegatedSessions");

            migrationBuilder.DropColumn(
                name: "MsalAccountId",
                table: "DelegatedSessions");

            migrationBuilder.DropColumn(
                name: "ProtectedTokenCache",
                table: "DelegatedSessions");

            migrationBuilder.DropColumn(
                name: "RevokeReason",
                table: "DelegatedSessions");

            migrationBuilder.DropColumn(
                name: "RevokedBy",
                table: "DelegatedSessions");
        }
    }
}
