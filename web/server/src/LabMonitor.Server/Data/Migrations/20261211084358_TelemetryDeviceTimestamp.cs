using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabMonitor.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class TelemetryDeviceTimestamp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Retried telemetry batches could be stored more than once before this migration.
            // Keep the first copy of each (device, sample time) so the unique index can be built.
            migrationBuilder.Sql("""
                DELETE FROM telemetry_samples t
                USING telemetry_samples keep
                WHERE t.device_id = keep.device_id
                  AND t.timestamp = keep.timestamp
                  AND t.id > keep.id;
                """);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "device_timestamp",
                table: "telemetry_samples",
                type: "timestamp with time zone",
                nullable: true);

            // Existing rows keep NULL (NULLs never conflict in a unique index). Rewriting every
            // row of a large table here could outlast the startup migration.
            migrationBuilder.CreateIndex(
                name: "ix_telemetry_samples_device_id_device_timestamp",
                table: "telemetry_samples",
                columns: new[] { "device_id", "device_timestamp" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_telemetry_samples_device_id_device_timestamp",
                table: "telemetry_samples");

            migrationBuilder.DropColumn(
                name: "device_timestamp",
                table: "telemetry_samples");
        }
    }
}
