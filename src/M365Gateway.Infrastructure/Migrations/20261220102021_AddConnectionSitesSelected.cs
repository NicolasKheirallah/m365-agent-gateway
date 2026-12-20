using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace M365Gateway.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddConnectionSitesSelected : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "SitesSelected",
                table: "Connections",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SitesSelected",
                table: "Connections");
        }
    }
}
