using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EdgeAI.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class UniversalDeviceRegistry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "connection_type",
                table: "devices",
                type: "character varying(48)",
                maxLength: 48,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "device_type_id",
                table: "devices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "firmware_version",
                table: "devices",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "integration_mode",
                table: "devices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "NativeEdgeAgent");

            migrationBuilder.AddColumn<Guid>(
                name: "manufacturer_id",
                table: "devices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "model_number",
                table: "devices",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "serial_number",
                table: "devices",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "device_adapter_configurations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    adapter_key = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    settings = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    poll_interval_seconds = table.Column<int>(type: "integer", nullable: false, defaultValue: 10),
                    enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    keep_original_payload = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_adapter_configurations", x => x.id);
                    table.CheckConstraint("ck_device_adapter_configurations_poll", "poll_interval_seconds between 1 and 86400");
                    table.ForeignKey(
                        name: "fk_device_adapter_configurations_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "device_capabilities",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    value = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_capabilities", x => x.id);
                    table.ForeignKey(
                        name: "fk_device_capabilities_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "device_categories",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    description = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_categories", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "device_connections",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    adapter_key = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    gateway_device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    connected_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_reading_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error_code = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: true),
                    reconnects = table.Column<long>(type: "bigint", nullable: false),
                    read_errors = table.Column<long>(type: "bigint", nullable: false),
                    timeouts = table.Column<long>(type: "bigint", nullable: false),
                    sampling_gaps = table.Column<long>(type: "bigint", nullable: false),
                    readings_published = table.Column<long>(type: "bigint", nullable: false),
                    bad_readings = table.Column<long>(type: "bigint", nullable: false),
                    diagnostics = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_connections", x => x.id);
                    table.ForeignKey(
                        name: "fk_device_connections_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_device_connections_devices_gateway_device_id",
                        column: x => x.gateway_device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "device_health_history",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    health = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    metrics = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    detail = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_health_history", x => x.id);
                    table.ForeignKey(
                        name: "fk_device_health_history_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "device_protocols",
                columns: table => new
                {
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    protocol = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_protocols", x => new { x.device_id, x.protocol });
                    table.ForeignKey(
                        name: "fk_device_protocols_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "device_relationships",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    child_device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    notes = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_relationships", x => x.id);
                    table.CheckConstraint("ck_device_relationships_not_itself", "parent_device_id <> child_device_id");
                    table.ForeignKey(
                        name: "fk_device_relationships_devices_child_device_id",
                        column: x => x.child_device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_device_relationships_devices_parent_device_id",
                        column: x => x.parent_device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "gateway_sync_history",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    gateway_device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    items_sent = table.Column<long>(type: "bigint", nullable: false),
                    items_pending = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    detail = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_gateway_sync_history", x => x.id);
                    table.ForeignKey(
                        name: "fk_gateway_sync_history_devices_gateway_device_id",
                        column: x => x.gateway_device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "gateways",
                columns: table => new
                {
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    connected_device_count = table.Column<int>(type: "integer", nullable: true),
                    mqtt_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    model_runtime_status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    buffered_items = table.Column<long>(type: "bigint", nullable: true),
                    last_sync_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_gateways", x => x.device_id);
                    table.ForeignKey(
                        name: "fk_gateways_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "manufacturers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    website = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    notes = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_manufacturers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "model_device_compatibility",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    result = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    execution_path = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    execution_device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    checks = table.Column<string>(type: "jsonb", nullable: false),
                    evaluated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    evaluated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_device_compatibility", x => x.id);
                    table.ForeignKey(
                        name: "fk_model_device_compatibility_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_model_device_compatibility_devices_execution_device_id",
                        column: x => x.execution_device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_model_device_compatibility_model_versions_model_version_id",
                        column: x => x.model_version_id,
                        principalTable: "model_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "model_inputs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    element_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    shape = table.Column<string>(type: "jsonb", nullable: true),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_inputs", x => x.id);
                    table.ForeignKey(
                        name: "fk_model_inputs_model_versions_model_version_id",
                        column: x => x.model_version_id,
                        principalTable: "model_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "model_metadata",
                columns: table => new
                {
                    model_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ir_version = table.Column<long>(type: "bigint", nullable: false),
                    producer_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    producer_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    domain = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    graph_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    description = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    opsets = table.Column<string>(type: "jsonb", nullable: false),
                    operators = table.Column<string>(type: "jsonb", nullable: false),
                    node_count = table.Column<int>(type: "integer", nullable: false),
                    initializer_count = table.Column<int>(type: "integer", nullable: false),
                    initializer_elements = table.Column<long>(type: "bigint", nullable: false),
                    external_files = table.Column<string>(type: "jsonb", nullable: false),
                    properties = table.Column<string>(type: "jsonb", nullable: false),
                    extracted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_metadata", x => x.model_version_id);
                    table.ForeignKey(
                        name: "fk_model_metadata_model_versions_model_version_id",
                        column: x => x.model_version_id,
                        principalTable: "model_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "model_outputs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    element_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    shape = table.Column<string>(type: "jsonb", nullable: true),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_outputs", x => x.id);
                    table.ForeignKey(
                        name: "fk_model_outputs_model_versions_model_version_id",
                        column: x => x.model_version_id,
                        principalTable: "model_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "model_validation_results",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    check_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    detail = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    validated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_validation_results", x => x.id);
                    table.ForeignKey(
                        name: "fk_model_validation_results_model_versions_model_version_id",
                        column: x => x.model_version_id,
                        principalTable: "model_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "projects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    customer = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    description = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    organisation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    health_policy = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    deployment_policy = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_projects", x => x.id);
                    table.ForeignKey(
                        name: "fk_projects_organisations_organisation_id",
                        column: x => x.organisation_id,
                        principalTable: "organisations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "device_types",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    category_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    default_integration_mode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    description = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_types", x => x.id);
                    table.ForeignKey(
                        name: "fk_device_types_device_categories_category_id",
                        column: x => x.category_id,
                        principalTable: "device_categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "adapter_errors",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    adapter_key = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: true),
                    device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    gateway_id = table.Column<Guid>(type: "uuid", nullable: true),
                    model_id = table.Column<Guid>(type: "uuid", nullable: true),
                    deployment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    component = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                    category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    severity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    error_code = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    original_error = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    message = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    resolution = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "Open"),
                    resolved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    occurrences = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    last_occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_adapter_errors", x => x.id);
                    table.ForeignKey(
                        name: "fk_adapter_errors_deployment_campaigns_deployment_id",
                        column: x => x.deployment_id,
                        principalTable: "deployment_campaigns",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_adapter_errors_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_adapter_errors_devices_gateway_id",
                        column: x => x.gateway_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_adapter_errors_models_model_id",
                        column: x => x.model_id,
                        principalTable: "models",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_adapter_errors_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "device_errors",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: true),
                    device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    gateway_id = table.Column<Guid>(type: "uuid", nullable: true),
                    model_id = table.Column<Guid>(type: "uuid", nullable: true),
                    deployment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    component = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                    category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    severity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    error_code = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    original_error = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    message = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    resolution = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "Open"),
                    resolved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    occurrences = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    last_occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_errors", x => x.id);
                    table.ForeignKey(
                        name: "fk_device_errors_deployment_campaigns_deployment_id",
                        column: x => x.deployment_id,
                        principalTable: "deployment_campaigns",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_device_errors_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_device_errors_devices_gateway_id",
                        column: x => x.gateway_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_device_errors_models_model_id",
                        column: x => x.model_id,
                        principalTable: "models",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_device_errors_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "device_readings",
                columns: table => new
                {
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    gateway_id = table.Column<Guid>(type: "uuid", nullable: true),
                    device_category = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    device_type = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    protocol = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    metric_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    number_value = table.Column<double>(type: "double precision", nullable: true),
                    boolean_value = table.Column<bool>(type: "boolean", nullable: true),
                    text_value = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    data_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    quality = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    quality_detail = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    original_payload_reference = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    schema_version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_device_readings", x => x.event_id);
                    table.CheckConstraint("ck_device_readings_gateway_is_not_source", "gateway_id is distinct from source_device_id");
                    table.ForeignKey(
                        name: "fk_device_readings_devices_gateway_id",
                        column: x => x.gateway_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_device_readings_devices_source_device_id",
                        column: x => x.source_device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_device_readings_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                },
                comment: "Canonical telemetry envelope: one row per metric value, whatever the device and protocol.");

            migrationBuilder.CreateTable(
                name: "project_devices",
                columns: table => new
                {
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    location = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_devices", x => new { x.project_id, x.device_id });
                    table.ForeignKey(
                        name: "fk_project_devices_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_project_devices_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_devices_device_type_id",
                table: "devices",
                column: "device_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_devices_integration_mode",
                table: "devices",
                column: "integration_mode");

            migrationBuilder.CreateIndex(
                name: "ix_devices_manufacturer_id",
                table: "devices",
                column: "manufacturer_id");

            migrationBuilder.CreateIndex(
                name: "ix_adapter_errors_deployment_id",
                table: "adapter_errors",
                column: "deployment_id");

            migrationBuilder.CreateIndex(
                name: "ix_adapter_errors_device_id_occurred_at",
                table: "adapter_errors",
                columns: new[] { "device_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_adapter_errors_gateway_id",
                table: "adapter_errors",
                column: "gateway_id");

            migrationBuilder.CreateIndex(
                name: "ix_adapter_errors_model_id",
                table: "adapter_errors",
                column: "model_id");

            migrationBuilder.CreateIndex(
                name: "ix_adapter_errors_project_id",
                table: "adapter_errors",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_adapter_errors_resolution",
                table: "adapter_errors",
                column: "resolution");

            migrationBuilder.CreateIndex(
                name: "ix_adapter_errors_severity_occurred_at",
                table: "adapter_errors",
                columns: new[] { "severity", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_device_adapter_configurations_device_id",
                table: "device_adapter_configurations",
                column: "device_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_device_capabilities_device_id_name",
                table: "device_capabilities",
                columns: new[] { "device_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_device_categories_code",
                table: "device_categories",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_device_connections_device_id",
                table: "device_connections",
                column: "device_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_device_connections_gateway_device_id",
                table: "device_connections",
                column: "gateway_device_id");

            migrationBuilder.CreateIndex(
                name: "ix_device_errors_deployment_id",
                table: "device_errors",
                column: "deployment_id");

            migrationBuilder.CreateIndex(
                name: "ix_device_errors_device_id_occurred_at",
                table: "device_errors",
                columns: new[] { "device_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_device_errors_gateway_id",
                table: "device_errors",
                column: "gateway_id");

            migrationBuilder.CreateIndex(
                name: "ix_device_errors_model_id",
                table: "device_errors",
                column: "model_id");

            migrationBuilder.CreateIndex(
                name: "ix_device_errors_project_id",
                table: "device_errors",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_device_errors_resolution",
                table: "device_errors",
                column: "resolution");

            migrationBuilder.CreateIndex(
                name: "ix_device_errors_severity_occurred_at",
                table: "device_errors",
                columns: new[] { "severity", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_device_health_history_device_id_recorded_at",
                table: "device_health_history",
                columns: new[] { "device_id", "recorded_at" });

            migrationBuilder.CreateIndex(
                name: "ix_device_readings_gateway_id",
                table: "device_readings",
                column: "gateway_id");

            migrationBuilder.CreateIndex(
                name: "ix_device_readings_project_id",
                table: "device_readings",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_device_readings_source_device_id_metric_name_timestamp",
                table: "device_readings",
                columns: new[] { "source_device_id", "metric_name", "timestamp" });

            migrationBuilder.CreateIndex(
                name: "ix_device_readings_timestamp",
                table: "device_readings",
                column: "timestamp");

            migrationBuilder.CreateIndex(
                name: "ix_device_relationships_child_device_id_parent_device_id_type",
                table: "device_relationships",
                columns: new[] { "child_device_id", "parent_device_id", "type" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_device_relationships_parent_device_id",
                table: "device_relationships",
                column: "parent_device_id");

            migrationBuilder.CreateIndex(
                name: "ux_device_relationships_one_gateway",
                table: "device_relationships",
                column: "child_device_id",
                unique: true,
                filter: "type = 'Gateway'");

            migrationBuilder.CreateIndex(
                name: "ix_device_types_category_id",
                table: "device_types",
                column: "category_id");

            migrationBuilder.CreateIndex(
                name: "ix_device_types_code",
                table: "device_types",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_gateway_sync_history_gateway_device_id_started_at",
                table: "gateway_sync_history",
                columns: new[] { "gateway_device_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_manufacturers_name",
                table: "manufacturers",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_model_device_compatibility_device_id",
                table: "model_device_compatibility",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "ix_model_device_compatibility_execution_device_id",
                table: "model_device_compatibility",
                column: "execution_device_id");

            migrationBuilder.CreateIndex(
                name: "ix_model_device_compatibility_model_version_id_device_id",
                table: "model_device_compatibility",
                columns: new[] { "model_version_id", "device_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_model_inputs_model_version_id_ordinal",
                table: "model_inputs",
                columns: new[] { "model_version_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_model_outputs_model_version_id_ordinal",
                table: "model_outputs",
                columns: new[] { "model_version_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_model_validation_results_model_version_id",
                table: "model_validation_results",
                column: "model_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_project_devices_device_id",
                table: "project_devices",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "ix_projects_code",
                table: "projects",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_projects_organisation_id",
                table: "projects",
                column: "organisation_id");

            migrationBuilder.AddForeignKey(
                name: "fk_devices_device_types_device_type_id",
                table: "devices",
                column: "device_type_id",
                principalTable: "device_types",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_devices_manufacturers_manufacturer_id",
                table: "devices",
                column: "manufacturer_id",
                principalTable: "manufacturers",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_devices_device_types_device_type_id",
                table: "devices");

            migrationBuilder.DropForeignKey(
                name: "fk_devices_manufacturers_manufacturer_id",
                table: "devices");

            migrationBuilder.DropTable(
                name: "adapter_errors");

            migrationBuilder.DropTable(
                name: "device_adapter_configurations");

            migrationBuilder.DropTable(
                name: "device_capabilities");

            migrationBuilder.DropTable(
                name: "device_connections");

            migrationBuilder.DropTable(
                name: "device_errors");

            migrationBuilder.DropTable(
                name: "device_health_history");

            migrationBuilder.DropTable(
                name: "device_protocols");

            migrationBuilder.DropTable(
                name: "device_readings");

            migrationBuilder.DropTable(
                name: "device_relationships");

            migrationBuilder.DropTable(
                name: "device_types");

            migrationBuilder.DropTable(
                name: "gateway_sync_history");

            migrationBuilder.DropTable(
                name: "gateways");

            migrationBuilder.DropTable(
                name: "manufacturers");

            migrationBuilder.DropTable(
                name: "model_device_compatibility");

            migrationBuilder.DropTable(
                name: "model_inputs");

            migrationBuilder.DropTable(
                name: "model_metadata");

            migrationBuilder.DropTable(
                name: "model_outputs");

            migrationBuilder.DropTable(
                name: "model_validation_results");

            migrationBuilder.DropTable(
                name: "project_devices");

            migrationBuilder.DropTable(
                name: "device_categories");

            migrationBuilder.DropTable(
                name: "projects");

            migrationBuilder.DropIndex(
                name: "ix_devices_device_type_id",
                table: "devices");

            migrationBuilder.DropIndex(
                name: "ix_devices_integration_mode",
                table: "devices");

            migrationBuilder.DropIndex(
                name: "ix_devices_manufacturer_id",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "connection_type",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "device_type_id",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "firmware_version",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "integration_mode",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "manufacturer_id",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "model_number",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "serial_number",
                table: "devices");
        }
    }
}
