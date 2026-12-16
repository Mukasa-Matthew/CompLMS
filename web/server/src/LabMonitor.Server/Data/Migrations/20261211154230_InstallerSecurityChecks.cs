using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabMonitor.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class InstallerSecurityChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "malware_details",
                table: "catalog_artifacts",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "malware_scanned_at",
                table: "catalog_artifacts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "signature_checked_at",
                table: "catalog_artifacts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "signature_details",
                table: "catalog_artifacts",
                type: "jsonb",
                nullable: true);

            // Artifacts analysed before these checks existed are checked on the next analysis cycle.
            migrationBuilder.Sql("UPDATE catalog_artifacts SET analysis_state = 'Queued', analysis_started_at = NULL WHERE analysis_state IN ('NeedsReview', 'AnalysisFailed');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "malware_details",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "malware_scanned_at",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "signature_checked_at",
                table: "catalog_artifacts");

            migrationBuilder.DropColumn(
                name: "signature_details",
                table: "catalog_artifacts");
        }
    }
}
