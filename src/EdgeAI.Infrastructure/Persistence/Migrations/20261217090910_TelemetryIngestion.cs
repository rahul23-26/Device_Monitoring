using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EdgeAI.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TelemetryIngestion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_device_telemetry_device_id_collected_at",
                table: "device_telemetry");

            migrationBuilder.CreateIndex(
                name: "brin_inference_telemetry_received_at",
                table: "inference_telemetry",
                column: "received_at")
                .Annotation("Npgsql:IndexMethod", "brin");

            migrationBuilder.CreateIndex(
                name: "brin_device_telemetry_received_at",
                table: "device_telemetry",
                column: "received_at")
                .Annotation("Npgsql:IndexMethod", "brin");

            migrationBuilder.CreateIndex(
                name: "ix_device_telemetry_device_id_collected_at",
                table: "device_telemetry",
                columns: new[] { "device_id", "collected_at" },
                unique: true,
                descending: new[] { false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "brin_inference_telemetry_received_at",
                table: "inference_telemetry");

            migrationBuilder.DropIndex(
                name: "brin_device_telemetry_received_at",
                table: "device_telemetry");

            migrationBuilder.DropIndex(
                name: "ix_device_telemetry_device_id_collected_at",
                table: "device_telemetry");

            migrationBuilder.CreateIndex(
                name: "ix_device_telemetry_device_id_collected_at",
                table: "device_telemetry",
                columns: new[] { "device_id", "collected_at" },
                descending: new[] { false, true });
        }
    }
}
