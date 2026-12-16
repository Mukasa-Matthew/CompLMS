using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabMonitor.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class SoftwarePackages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "software_packages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    publisher = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    archived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    archived_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_software_packages", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "package_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_id = table.Column<Guid>(type: "uuid", nullable: false),
                    artifact_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    install_arguments = table.Column<List<string>>(type: "text[]", nullable: false),
                    success_exit_codes = table.Column<List<int>>(type: "integer[]", nullable: false),
                    reboot_exit_codes = table.Column<List<int>>(type: "integer[]", nullable: false),
                    timeout_minutes = table.Column<int>(type: "integer", nullable: false),
                    min_free_disk_mb = table.Column<int>(type: "integer", nullable: false),
                    detection_display_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    detection_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    detection_version_match = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    uninstall_arguments = table.Column<List<string>>(type: "text[]", nullable: true),
                    requires_license = table.Column<bool>(type: "boolean", nullable: false),
                    license_note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    execution_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    security_reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    security_reviewed_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    reviewed_signature_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    reviewed_malware_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    signature_exception_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    tested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tested_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    test_evidence = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    test_device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tested_execution_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    last_test_result = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    approved_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    approved_execution_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    approved_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    revoked_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_package_versions", x => x.id);
                    table.ForeignKey(
                        name: "FK_package_versions_catalog_artifacts_artifact_id",
                        column: x => x.artifact_id,
                        principalTable: "catalog_artifacts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_package_versions_software_packages_package_id",
                        column: x => x.package_id,
                        principalTable: "software_packages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_package_versions_artifact_id",
                table: "package_versions",
                column: "artifact_id");

            migrationBuilder.CreateIndex(
                name: "ix_package_versions_package_id_version",
                table: "package_versions",
                columns: new[] { "package_id", "version" });

            migrationBuilder.CreateIndex(
                name: "ix_software_packages_name",
                table: "software_packages",
                column: "name",
                unique: true,
                filter: "archived_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "package_versions");

            migrationBuilder.DropTable(
                name: "software_packages");
        }
    }
}
