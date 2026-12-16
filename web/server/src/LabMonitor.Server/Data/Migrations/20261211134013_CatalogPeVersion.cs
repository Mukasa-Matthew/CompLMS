using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabMonitor.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class CatalogPeVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "metadata_status",
                table: "catalog_artifacts",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Pending");

            migrationBuilder.AddColumn<string>(
                name: "pe_version_metadata",
                table: "catalog_artifacts",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "metadata_status",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "pe_version_metadata",
                table: "catalog_artifacts");
        }
    }
}
