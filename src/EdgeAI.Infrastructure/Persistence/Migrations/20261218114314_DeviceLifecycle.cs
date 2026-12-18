using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EdgeAI.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeviceLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "decommissioned_at",
                table: "devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "hostname",
                table: "devices",
                type: "character varying(253)",
                maxLength: 253,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "project",
                table: "devices",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "device_code",
                table: "device_enrollment_tokens",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_devices_project",
                table: "devices",
                column: "project");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_devices_project",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "decommissioned_at",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "hostname",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "project",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "device_code",
                table: "device_enrollment_tokens");
        }
    }
}
