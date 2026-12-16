using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabMonitor.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ManagementTrustAnchors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "epoch",
                table: "management_recovery_state",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "highest_reported_epoch",
                table: "management_recovery_state",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "highest_reported_trust_sequence",
                table: "management_recovery_state",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "rollback_detected_at",
                table: "management_recovery_state",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "trust_sequence",
                table: "management_recovery_state",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<Guid>(
                name: "batch_id",
                table: "device_tasks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "not_before",
                table: "device_tasks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "parameters",
                table: "device_tasks",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.CreateIndex(
                name: "ix_device_tasks_batch_id",
                table: "device_tasks",
                column: "batch_id");
        
            // Tasks are now signed with a monotonic epoch, which existing installations do not have yet.
            // Require a management administrator to activate again; that starts epoch 1 and a new generation.
            migrationBuilder.Sql("UPDATE management_recovery_state SET status = 'RecoveryRequired' WHERE status = 'Active';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_device_tasks_batch_id",
                table: "device_tasks");

            migrationBuilder.DropColumn(
                name: "epoch",
                table: "management_recovery_state");

            migrationBuilder.DropColumn(
                name: "highest_reported_epoch",
                table: "management_recovery_state");

            migrationBuilder.DropColumn(
                name: "highest_reported_trust_sequence",
                table: "management_recovery_state");

            migrationBuilder.DropColumn(
                name: "rollback_detected_at",
                table: "management_recovery_state");

            migrationBuilder.DropColumn(
                name: "trust_sequence",
                table: "management_recovery_state");

            migrationBuilder.DropColumn(
                name: "batch_id",
                table: "device_tasks");

            migrationBuilder.DropColumn(
                name: "not_before",
                table: "device_tasks");

            migrationBuilder.DropColumn(
                name: "parameters",
                table: "device_tasks");
        }
    }
}
