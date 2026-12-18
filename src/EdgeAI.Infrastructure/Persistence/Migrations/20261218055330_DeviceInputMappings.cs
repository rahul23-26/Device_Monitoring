using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EdgeAI.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeviceInputMappings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "device_input_mappings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_input = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    fields = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    max_age_seconds = table.Column<int>(type: "integer", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_input_mappings", x => x.id);
                    table.CheckConstraint("ck_device_input_mappings_max_age", "max_age_seconds between 1 and 86400");
                    table.ForeignKey(
                        name: "fk_device_input_mappings_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_device_input_mappings_models_model_id",
                        column: x => x.model_id,
                        principalTable: "models",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_device_input_mappings_device_id_model_id_model_input",
                table: "device_input_mappings",
                columns: new[] { "device_id", "model_id", "model_input" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_device_input_mappings_model_id",
                table: "device_input_mappings",
                column: "model_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "device_input_mappings");
        }
    }
}
