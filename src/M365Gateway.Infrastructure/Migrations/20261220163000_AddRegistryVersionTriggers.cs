using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace M365Gateway.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRegistryVersionTriggers : Migration
    {
        /// <summary>
        /// Adds the registry version counter (AGW-PERF-003). Every insert, delete, and update of a decision-relevant
        /// column of Agents, Connections, or Policies bumps the counter in the same transaction as the write. Only
        /// Agents.LastUsedAt is exempt: it feeds a throttle, never a decision.
        /// </summary>
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "CREATE TABLE \"RegistryVersion\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_RegistryVersion\" PRIMARY KEY CHECK (\"Id\" = 1), \"Version\" INTEGER NOT NULL);");
            migrationBuilder.Sql(
                "INSERT INTO \"RegistryVersion\" (\"Id\", \"Version\") VALUES (1, 0);");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_Agents_RegistryVersion_Insert\" AFTER INSERT ON \"Agents\" BEGIN UPDATE RegistryVersion SET Version = Version + 1 WHERE Id = 1; END;");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_Agents_RegistryVersion_Update\" AFTER UPDATE OF Id, Name, Description, Owner, OwnerObjectId, BackupOwnerObjectId, ClientType, ConnectionId, PolicyId, AllowedToolsJson, AllowedTenantsJson, AllowedUserObjectIdsJson, EntraClientId, KeyHash, KeyPrefix, Status, CreatedAt, UpdatedAt, KeyRotatedAt, KeyExpiresAt, DailyCallQuota, MonthlyCallQuota ON \"Agents\" BEGIN UPDATE RegistryVersion SET Version = Version + 1 WHERE Id = 1; END;");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_Agents_RegistryVersion_Delete\" AFTER DELETE ON \"Agents\" BEGIN UPDATE RegistryVersion SET Version = Version + 1 WHERE Id = 1; END;");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_Connections_RegistryVersion_Insert\" AFTER INSERT ON \"Connections\" BEGIN UPDATE RegistryVersion SET Version = Version + 1 WHERE Id = 1; END;");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_Connections_RegistryVersion_Update\" AFTER UPDATE OF Id, AuthenticationMode, ClientId, CreatedAt, CredentialReference, Description, GraphBaseUrl, Name, Provider, SimulatedDelegatedPermissionsJson, SitesSelected, Status, TenantId, TenantName, UpdatedAt ON \"Connections\" BEGIN UPDATE RegistryVersion SET Version = Version + 1 WHERE Id = 1; END;");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_Connections_RegistryVersion_Delete\" AFTER DELETE ON \"Connections\" BEGIN UPDATE RegistryVersion SET Version = Version + 1 WHERE Id = 1; END;");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_Policies_RegistryVersion_Insert\" AFTER INSERT ON \"Policies\" BEGIN UPDATE RegistryVersion SET Version = Version + 1 WHERE Id = 1; END;");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_Policies_RegistryVersion_Update\" AFTER UPDATE OF Id, CreatedAt, CreatedBy, Description, DocumentJson, IsActive, Name, ScenariosJson, UpdatedAt, UpdatedBy, Version ON \"Policies\" BEGIN UPDATE RegistryVersion SET Version = Version + 1 WHERE Id = 1; END;");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_Policies_RegistryVersion_Delete\" AFTER DELETE ON \"Policies\" BEGIN UPDATE RegistryVersion SET Version = Version + 1 WHERE Id = 1; END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS \"TR_Agents_RegistryVersion_Insert\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS \"TR_Agents_RegistryVersion_Update\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS \"TR_Agents_RegistryVersion_Delete\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS \"TR_Connections_RegistryVersion_Insert\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS \"TR_Connections_RegistryVersion_Update\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS \"TR_Connections_RegistryVersion_Delete\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS \"TR_Policies_RegistryVersion_Insert\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS \"TR_Policies_RegistryVersion_Update\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS \"TR_Policies_RegistryVersion_Delete\";");
            migrationBuilder.Sql(
                "DROP TABLE IF EXISTS \"RegistryVersion\";");
        }
    }
}
