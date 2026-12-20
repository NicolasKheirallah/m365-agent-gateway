using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace M365Gateway.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAuditCheckpoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuditCheckpoints",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    LastEventId = table.Column<long>(type: "INTEGER", nullable: false),
                    LastEventHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    FirstArchivedEventId = table.Column<long>(type: "INTEGER", nullable: true),
                    ArchivedEventCount = table.Column<long>(type: "INTEGER", nullable: true),
                    ArchiveFileName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ArchiveSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    Signature = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    SignatureKeyId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditCheckpoints", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditCheckpoints_LastEventId",
                table: "AuditCheckpoints",
                column: "LastEventId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditCheckpoints");
        }
    }
}
