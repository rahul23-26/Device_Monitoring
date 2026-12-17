using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EdgeAI.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeviceDataSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "data_source",
                table: "inference_telemetry",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Unknown");

            migrationBuilder.AddColumn<string>(
                name: "data_source",
                table: "devices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Unknown");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_heartbeat_at",
                table: "devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "test_faults",
                table: "devices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // One index step per device, also with millions of samples (ix_device_telemetry_device_id_collected_at).
            migrationBuilder.Sql("""
                CREATE OR REPLACE VIEW device_latest_telemetry AS
                SELECT d.id AS device_id, s.collected_at, s.cpu_percent, s.memory_used_mb, s.memory_total_mb, s.disk_used_mb, s.disk_total_mb, s.buffered_items
                FROM devices d
                CROSS JOIN LATERAL (SELECT t.* FROM device_telemetry t WHERE t.device_id = d.id ORDER BY t.collected_at DESC LIMIT 1) s;
                COMMENT ON VIEW device_latest_telemetry IS 'Newest resource sample of each device; devices without samples are missing.';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP VIEW IF EXISTS device_latest_telemetry;");

            migrationBuilder.DropColumn(
                name: "data_source",
                table: "inference_telemetry");

            migrationBuilder.DropColumn(
                name: "data_source",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "last_heartbeat_at",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "test_faults",
                table: "devices");
        }
    }
}
