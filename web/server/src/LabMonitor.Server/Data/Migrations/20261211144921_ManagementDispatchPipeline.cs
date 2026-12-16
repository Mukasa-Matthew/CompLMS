using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabMonitor.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ManagementDispatchPipeline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "activated_at",
                table: "management_recovery_state",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "activated_by",
                table: "management_recovery_state",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                table: "management_recovery_state",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "RecoveryRequired");

            migrationBuilder.AddColumn<string>(
                name: "management_capabilities",
                table: "devices",
                type: "character varying(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "management_polled_at",
                table: "devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "management_protocol",
                table: "devices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "completed_at",
                table: "device_tasks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "created_by",
                table: "device_tasks",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "generation",
                table: "device_tasks",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "leased_at",
                table: "device_tasks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "outcome",
                table: "device_tasks",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "progress_message",
                table: "device_tasks",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "progress_percent",
                table: "device_tasks",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "result_code",
                table: "device_tasks",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "result_detail",
                table: "device_tasks",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "signing_key_id",
                table: "device_tasks",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "started_at",
                table: "device_tasks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "management_signing_keys",
                columns: table => new
                {
                    key_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    public_key = table.Column<byte[]>(type: "bytea", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    activated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    retired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_management_signing_keys", x => x.key_id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_management_signing_keys_state",
                table: "management_signing_keys",
                column: "state",
                unique: true,
                filter: "state = 'Active'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "management_signing_keys");

            migrationBuilder.DropColumn(
                name: "activated_at",
                table: "management_recovery_state");

            migrationBuilder.DropColumn(
                name: "activated_by",
                table: "management_recovery_state");

            migrationBuilder.DropColumn(
                name: "status",
                table: "management_recovery_state");

            migrationBuilder.DropColumn(
                name: "management_capabilities",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "management_polled_at",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "management_protocol",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "completed_at",
                table: "device_tasks");

            migrationBuilder.DropColumn(
                name: "created_by",
                table: "device_tasks");

            migrationBuilder.DropColumn(
                name: "generation",
                table: "device_tasks");

            migrationBuilder.DropColumn(
                name: "leased_at",
                table: "device_tasks");

            migrationBuilder.DropColumn(
                name: "outcome",
                table: "device_tasks");

            migrationBuilder.DropColumn(
                name: "progress_message",
                table: "device_tasks");

            migrationBuilder.DropColumn(
                name: "progress_percent",
                table: "device_tasks");

            migrationBuilder.DropColumn(
                name: "result_code",
                table: "device_tasks");

            migrationBuilder.DropColumn(
                name: "result_detail",
                table: "device_tasks");

            migrationBuilder.DropColumn(
                name: "signing_key_id",
                table: "device_tasks");

            migrationBuilder.DropColumn(
                name: "started_at",
                table: "device_tasks");
        }
    }
}
