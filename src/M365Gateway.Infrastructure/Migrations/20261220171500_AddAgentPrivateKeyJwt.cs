using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace M365Gateway.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAgentPrivateKeyJwt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AssertionKeysJson",
                table: "Agents",
                type: "TEXT",
                maxLength: 8000,
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "AuthMethod",
                table: "Agents",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "key");

            migrationBuilder.CreateTable(
                name: "AgentAssertionReplays",
                columns: table => new
                {
                    AgentId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    JwtIdHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ExpiresAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentAssertionReplays", x => new { x.AgentId, x.JwtIdHash });
                });

            migrationBuilder.CreateIndex(
                name: "IX_AgentAssertionReplays_ExpiresAt",
                table: "AgentAssertionReplays",
                column: "ExpiresAt");

            // AuthMethod and AssertionKeysJson decide authentication, so changing them must bump the registry version
            // (AGW-PERF-003). SQLite cannot alter a trigger, so the update trigger is dropped and recreated with both columns.
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS \"TR_Agents_RegistryVersion_Update\";");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_Agents_RegistryVersion_Update\" AFTER UPDATE OF Id, Name, Description, Owner, OwnerObjectId, BackupOwnerObjectId, ClientType, ConnectionId, PolicyId, AllowedToolsJson, AllowedTenantsJson, AllowedUserObjectIdsJson, EntraClientId, KeyHash, KeyPrefix, Status, CreatedAt, UpdatedAt, KeyRotatedAt, KeyExpiresAt, DailyCallQuota, MonthlyCallQuota, AuthMethod, AssertionKeysJson ON \"Agents\" BEGIN UPDATE RegistryVersion SET Version = Version + 1 WHERE Id = 1; END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Dropping a column can rebuild the Agents table, which discards its triggers, so all three are
            // dropped first and recreated after the columns are gone.
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS \"TR_Agents_RegistryVersion_Insert\";");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS \"TR_Agents_RegistryVersion_Update\";");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS \"TR_Agents_RegistryVersion_Delete\";");

            migrationBuilder.DropTable(
                name: "AgentAssertionReplays");

            migrationBuilder.Sql("ALTER TABLE \"Agents\" DROP COLUMN \"AssertionKeysJson\";");

            migrationBuilder.Sql("ALTER TABLE \"Agents\" DROP COLUMN \"AuthMethod\";");

            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_Agents_RegistryVersion_Insert\" AFTER INSERT ON \"Agents\" BEGIN UPDATE RegistryVersion SET Version = Version + 1 WHERE Id = 1; END;");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_Agents_RegistryVersion_Update\" AFTER UPDATE OF Id, Name, Description, Owner, OwnerObjectId, BackupOwnerObjectId, ClientType, ConnectionId, PolicyId, AllowedToolsJson, AllowedTenantsJson, AllowedUserObjectIdsJson, EntraClientId, KeyHash, KeyPrefix, Status, CreatedAt, UpdatedAt, KeyRotatedAt, KeyExpiresAt, DailyCallQuota, MonthlyCallQuota ON \"Agents\" BEGIN UPDATE RegistryVersion SET Version = Version + 1 WHERE Id = 1; END;");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_Agents_RegistryVersion_Delete\" AFTER DELETE ON \"Agents\" BEGIN UPDATE RegistryVersion SET Version = Version + 1 WHERE Id = 1; END;");
        }
    }
}
