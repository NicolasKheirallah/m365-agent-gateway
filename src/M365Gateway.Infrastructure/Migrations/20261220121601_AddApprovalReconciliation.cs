using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace M365Gateway.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddApprovalReconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ReconciledAt",
                table: "Approvals",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReconciledBy",
                table: "Approvals",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReconciliationNote",
                table: "Approvals",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ReconciledAt",
                table: "Approvals");

            migrationBuilder.DropColumn(
                name: "ReconciledBy",
                table: "Approvals");

            migrationBuilder.DropColumn(
                name: "ReconciliationNote",
                table: "Approvals");
        }
    }
}
