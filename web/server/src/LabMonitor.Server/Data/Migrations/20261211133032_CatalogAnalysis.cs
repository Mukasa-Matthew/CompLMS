using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabMonitor.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class CatalogAnalysis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "analysis_started_at",
                table: "catalog_artifacts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "analysis_state",
                table: "catalog_artifacts",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Queued");

            migrationBuilder.AddColumn<string>(
                name: "architecture",
                table: "catalog_artifacts",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "architecture_source",
                table: "catalog_artifacts",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "malware_status",
                table: "catalog_artifacts",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "ScannerUnavailable");

            migrationBuilder.AddColumn<string>(
                name: "signature_status",
                table: "catalog_artifacts",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "VerificationUnavailable");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "analysis_started_at",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "analysis_state",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "architecture",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "architecture_source",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "malware_status",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "signature_status",
                table: "catalog_artifacts");
        }
    }
}
