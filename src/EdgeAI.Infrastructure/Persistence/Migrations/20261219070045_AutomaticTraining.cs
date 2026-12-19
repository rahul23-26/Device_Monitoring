using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace EdgeAI.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AutomaticTraining : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "anomaly_threshold",
                table: "model_versions",
                type: "double precision",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "training_datasets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    schema_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    features = table.Column<string[]>(type: "text[]", nullable: false),
                    sample_count = table.Column<long>(type: "bigint", nullable: false),
                    first_reading_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_reading_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    device_sample_count = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_training_datasets", x => x.id);
                    table.ForeignKey(
                        name: "fk_training_datasets_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "training_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    scope = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    trained_on = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    device_class_id = table.Column<Guid>(type: "uuid", nullable: true),
                    device_category_id = table.Column<Guid>(type: "uuid", nullable: true),
                    device_codes = table.Column<string[]>(type: "text[]", nullable: false),
                    schema_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    features = table.Column<string[]>(type: "text[]", nullable: false),
                    left_out = table.Column<string[]>(type: "text[]", nullable: false),
                    samples = table.Column<int>(type: "integer", nullable: false),
                    training_samples = table.Column<int>(type: "integer", nullable: false),
                    holdout_samples = table.Column<int>(type: "integer", nullable: false),
                    components = table.Column<int>(type: "integer", nullable: true),
                    explained_variance = table.Column<double>(type: "double precision", nullable: true),
                    threshold = table.Column<double>(type: "double precision", nullable: true),
                    false_alarm_rate = table.Column<double>(type: "double precision", nullable: true),
                    current_false_alarm_rate = table.Column<double>(type: "double precision", nullable: true),
                    current_model_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    reason = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    metrics = table.Column<string>(type: "jsonb", nullable: false),
                    model_object_key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    baseline_stats = table.Column<string>(type: "jsonb", nullable: true),
                    model_id = table.Column<Guid>(type: "uuid", nullable: true),
                    model_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    campaign_id = table.Column<Guid>(type: "uuid", nullable: true),
                    agent_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_training_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_training_runs_deployment_campaigns_campaign_id",
                        column: x => x.campaign_id,
                        principalTable: "deployment_campaigns",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_training_runs_device_categories_device_category_id",
                        column: x => x.device_category_id,
                        principalTable: "device_categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_training_runs_device_classes_device_class_id",
                        column: x => x.device_class_id,
                        principalTable: "device_classes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_training_runs_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_training_runs_model_versions_model_version_id",
                        column: x => x.model_version_id,
                        principalTable: "model_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_training_runs_models_model_id",
                        column: x => x.model_id,
                        principalTable: "models",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "training_readings",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    dataset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ts = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    values = table.Column<double[]>(type: "double precision[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_training_readings", x => x.id);
                    table.ForeignKey(
                        name: "fk_training_readings_training_datasets_dataset_id",
                        column: x => x.dataset_id,
                        principalTable: "training_datasets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_training_datasets_device_id_schema_key",
                table: "training_datasets",
                columns: new[] { "device_id", "schema_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_training_datasets_schema_key",
                table: "training_datasets",
                column: "schema_key");

            migrationBuilder.CreateIndex(
                name: "brin_training_readings_ts",
                table: "training_readings",
                column: "ts")
                .Annotation("Npgsql:IndexMethod", "brin");

            migrationBuilder.CreateIndex(
                name: "ix_training_readings_dataset_id_ts",
                table: "training_readings",
                columns: new[] { "dataset_id", "ts" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_training_runs_campaign_id",
                table: "training_runs",
                column: "campaign_id");

            migrationBuilder.CreateIndex(
                name: "ix_training_runs_device_category_id",
                table: "training_runs",
                column: "device_category_id");

            migrationBuilder.CreateIndex(
                name: "ix_training_runs_device_class_id",
                table: "training_runs",
                column: "device_class_id");

            migrationBuilder.CreateIndex(
                name: "ix_training_runs_device_id_agent_run_id",
                table: "training_runs",
                columns: new[] { "device_id", "agent_run_id" },
                unique: true,
                filter: "agent_run_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_training_runs_device_id_created_at",
                table: "training_runs",
                columns: new[] { "device_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_training_runs_model_id",
                table: "training_runs",
                column: "model_id");

            migrationBuilder.CreateIndex(
                name: "ix_training_runs_model_version_id",
                table: "training_runs",
                column: "model_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_training_runs_scope_schema_key_created_at",
                table: "training_runs",
                columns: new[] { "scope", "schema_key", "created_at" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ix_training_runs_status",
                table: "training_runs",
                column: "status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "training_readings");

            migrationBuilder.DropTable(
                name: "training_runs");

            migrationBuilder.DropTable(
                name: "training_datasets");

            migrationBuilder.DropColumn(
                name: "anomaly_threshold",
                table: "model_versions");
        }
    }
}
