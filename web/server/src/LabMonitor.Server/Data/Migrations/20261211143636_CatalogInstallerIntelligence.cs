using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabMonitor.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class CatalogInstallerIntelligence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The earlier flat PE metadata had no provenance. Rename the column and re-analyze every
            // artifact so all stored metadata uses the new value-and-source format.
            migrationBuilder.RenameColumn(
                name: "pe_version_metadata",
                table: "catalog_artifacts",
                newName: "extracted_metadata");

            migrationBuilder.AddColumn<string>(
                name: "suggestions",
                table: "catalog_artifacts",
                type: "jsonb",
                nullable: true);

            migrationBuilder.Sql("UPDATE catalog_artifacts SET extracted_metadata = NULL, metadata_status = 'Pending', analysis_state = 'Queued', analysis_started_at = NULL;");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "analyzed_at",
                table: "catalog_artifacts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "icon",
                table: "catalog_artifacts",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "icon_content_type",
                table: "catalog_artifacts",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "icon_source",
                table: "catalog_artifacts",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "installer_technology",
                table: "catalog_artifacts",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "installer_technology_evidence",
                table: "catalog_artifacts",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "analyzed_at",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "suggestions",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "icon",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "icon_content_type",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "icon_source",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "installer_technology",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "installer_technology_evidence",
                table: "catalog_artifacts");

            migrationBuilder.RenameColumn(
                name: "extracted_metadata",
                table: "catalog_artifacts",
                newName: "pe_version_metadata");
        }
    }
}
