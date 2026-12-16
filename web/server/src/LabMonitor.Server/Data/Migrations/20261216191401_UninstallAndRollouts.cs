using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabMonitor.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class UninstallAndRollouts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "action",
                table: "software_deployments",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Install");

            migrationBuilder.AddColumn<Guid>(
                name: "rollout_id",
                table: "software_deployments",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "software_rollouts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    lab = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    target_count = table.Column<int>(type: "integer", nullable: false),
                    canary_size = table.Column<int>(type: "integer", nullable: false),
                    max_concurrent = table.Column<int>(type: "integer", nullable: false),
                    max_failures = table.Column<int>(type: "integer", nullable: false),
                    acknowledged_failures = table.Column<int>(type: "integer", nullable: false),
                    state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    state_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_software_rollouts", x => x.id);
                    table.ForeignKey(
                        name: "FK_software_rollouts_package_versions_package_version_id",
                        column: x => x.package_version_id,
                        principalTable: "package_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "software_rollout_targets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    rollout_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order = table.Column<int>(type: "integer", nullable: false),
                    is_canary = table.Column<bool>(type: "boolean", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    deployment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_software_rollout_targets", x => x.id);
                    table.ForeignKey(
                        name: "FK_software_rollout_targets_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_software_rollout_targets_software_rollouts_rollout_id",
                        column: x => x.rollout_id,
                        principalTable: "software_rollouts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_software_deployments_rollout_id",
                table: "software_deployments",
                column: "rollout_id");

            migrationBuilder.CreateIndex(
                name: "ix_software_rollout_targets_device_id",
                table: "software_rollout_targets",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "ix_software_rollout_targets_rollout_id_device_id",
                table: "software_rollout_targets",
                columns: new[] { "rollout_id", "device_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_software_rollout_targets_rollout_id_order",
                table: "software_rollout_targets",
                columns: new[] { "rollout_id", "order" });

            migrationBuilder.CreateIndex(
                name: "ix_software_rollouts_package_version_id_created_at",
                table: "software_rollouts",
                columns: new[] { "package_version_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_software_rollouts_state",
                table: "software_rollouts",
                column: "state");

            migrationBuilder.AddForeignKey(
                name: "FK_software_deployments_software_rollouts_rollout_id",
                table: "software_deployments",
                column: "rollout_id",
                principalTable: "software_rollouts",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_software_deployments_software_rollouts_rollout_id",
                table: "software_deployments");

            migrationBuilder.DropTable(
                name: "software_rollout_targets");

            migrationBuilder.DropTable(
                name: "software_rollouts");

            migrationBuilder.DropIndex(
                name: "ix_software_deployments_rollout_id",
                table: "software_deployments");

            migrationBuilder.DropColumn(
                name: "action",
                table: "software_deployments");

            migrationBuilder.DropColumn(
                name: "rollout_id",
                table: "software_deployments");
        }
    }
}
