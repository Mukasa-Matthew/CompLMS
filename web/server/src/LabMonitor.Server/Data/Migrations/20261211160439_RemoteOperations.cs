using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabMonitor.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoteOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "target_device_id",
                table: "device_tasks",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "management_batches",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    not_before = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    parameters = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    lab = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    target_count = table.Column<int>(type: "integer", nullable: false),
                    queued_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_management_batches", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_management_batches_created_at",
                table: "management_batches",
                column: "created_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "management_batches");

            migrationBuilder.DropColumn(
                name: "target_device_id",
                table: "device_tasks");
        }
    }
}
