using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EdgeAI.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CommonModules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "organisation_id",
                table: "users",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "organisation_id",
                table: "notifications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "organisation_id",
                table: "devices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "organisation_id",
                table: "device_groups",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "organisation_id",
                table: "device_enrollment_tokens",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "organisation_id",
                table: "deployment_campaigns",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "anomaly_reviews",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    window_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    window_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    inference_count = table.Column<int>(type: "integer", nullable: false),
                    anomaly_count = table.Column<int>(type: "integer", nullable: false),
                    max_score = table.Column<double>(type: "double precision", nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    note = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    reviewed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_anomaly_reviews", x => x.id);
                    table.ForeignKey(
                        name: "fk_anomaly_reviews_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_anomaly_reviews_model_versions_model_version_id",
                        column: x => x.model_version_id,
                        principalTable: "model_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_anomaly_reviews_users_reviewed_by",
                        column: x => x.reviewed_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "documents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    entity_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    content_type = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    checksum_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    object_key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    description = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    uploaded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    uploaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_documents", x => x.id);
                    table.ForeignKey(
                        name: "fk_documents_users_uploaded_by",
                        column: x => x.uploaded_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "model_evaluations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dataset = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    sample_count = table.Column<int>(type: "integer", nullable: false),
                    passed = table.Column<bool>(type: "boolean", nullable: false),
                    metrics = table.Column<string>(type: "jsonb", nullable: false),
                    checks = table.Column<string>(type: "jsonb", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_evaluations", x => x.id);
                    table.ForeignKey(
                        name: "fk_model_evaluations_model_versions_model_version_id",
                        column: x => x.model_version_id,
                        principalTable: "model_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_model_evaluations_users_created_by",
                        column: x => x.created_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "organisations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_organisations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "webhook_connectors",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    url = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    events = table.Column<string[]>(type: "text[]", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_webhook_connectors", x => x.id);
                    table.ForeignKey(
                        name: "fk_webhook_connectors_users_created_by",
                        column: x => x.created_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "approval_requests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    entity_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    summary = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    request_comment = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision_comment = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    organisation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_approval_requests", x => x.id);
                    table.CheckConstraint("ck_approval_requests_two_people", "decided_by IS NULL OR status = 'Withdrawn' OR decided_by <> requested_by");
                    table.ForeignKey(
                        name: "fk_approval_requests_organisations_organisation_id",
                        column: x => x.organisation_id,
                        principalTable: "organisations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_approval_requests_users_decided_by",
                        column: x => x.decided_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_approval_requests_users_requested_by",
                        column: x => x.requested_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "webhook_deliveries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    connector_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    response_code = table.Column<int>(type: "integer", nullable: true),
                    last_error = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_webhook_deliveries", x => x.id);
                    table.ForeignKey(
                        name: "fk_webhook_deliveries_webhook_connectors_connector_id",
                        column: x => x.connector_id,
                        principalTable: "webhook_connectors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_users_organisation_id",
                table: "users",
                column: "organisation_id");

            migrationBuilder.CreateIndex(
                name: "ix_notifications_organisation_id",
                table: "notifications",
                column: "organisation_id");

            migrationBuilder.CreateIndex(
                name: "ix_devices_organisation_id",
                table: "devices",
                column: "organisation_id");

            migrationBuilder.CreateIndex(
                name: "ix_device_groups_organisation_id",
                table: "device_groups",
                column: "organisation_id");

            migrationBuilder.CreateIndex(
                name: "ix_device_enrollment_tokens_organisation_id",
                table: "device_enrollment_tokens",
                column: "organisation_id");

            migrationBuilder.CreateIndex(
                name: "ix_deployment_campaigns_organisation_id",
                table: "deployment_campaigns",
                column: "organisation_id");

            migrationBuilder.CreateIndex(
                name: "ix_anomaly_reviews_device_id_window_start",
                table: "anomaly_reviews",
                columns: new[] { "device_id", "window_start" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_anomaly_reviews_model_version_id",
                table: "anomaly_reviews",
                column: "model_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_anomaly_reviews_reviewed_by",
                table: "anomaly_reviews",
                column: "reviewed_by");

            migrationBuilder.CreateIndex(
                name: "ix_anomaly_reviews_status_window_start",
                table: "anomaly_reviews",
                columns: new[] { "status", "window_start" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_approval_requests_decided_by",
                table: "approval_requests",
                column: "decided_by");

            migrationBuilder.CreateIndex(
                name: "ix_approval_requests_organisation_id",
                table: "approval_requests",
                column: "organisation_id");

            migrationBuilder.CreateIndex(
                name: "ix_approval_requests_requested_by",
                table: "approval_requests",
                column: "requested_by");

            migrationBuilder.CreateIndex(
                name: "ix_approval_requests_status_requested_at",
                table: "approval_requests",
                columns: new[] { "status", "requested_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ux_approval_requests_open",
                table: "approval_requests",
                columns: new[] { "entity_type", "entity_id" },
                unique: true,
                filter: "status IN ('Pending', 'Approved')");

            migrationBuilder.CreateIndex(
                name: "ix_documents_entity_type_entity_id",
                table: "documents",
                columns: new[] { "entity_type", "entity_id" });

            migrationBuilder.CreateIndex(
                name: "ix_documents_uploaded_by",
                table: "documents",
                column: "uploaded_by");

            migrationBuilder.CreateIndex(
                name: "ix_model_evaluations_created_by",
                table: "model_evaluations",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_model_evaluations_model_version_id_created_at",
                table: "model_evaluations",
                columns: new[] { "model_version_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_organisations_code",
                table: "organisations",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_webhook_connectors_created_by",
                table: "webhook_connectors",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_webhook_connectors_name",
                table: "webhook_connectors",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_webhook_deliveries_connector_id_created_at",
                table: "webhook_deliveries",
                columns: new[] { "connector_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_webhook_deliveries_due",
                table: "webhook_deliveries",
                column: "next_attempt_at",
                filter: "status = 'Pending'");

            migrationBuilder.AddForeignKey(
                name: "fk_deployment_campaigns_organisations_organisation_id",
                table: "deployment_campaigns",
                column: "organisation_id",
                principalTable: "organisations",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_device_enrollment_tokens_organisations_organisation_id",
                table: "device_enrollment_tokens",
                column: "organisation_id",
                principalTable: "organisations",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_device_groups_organisations_organisation_id",
                table: "device_groups",
                column: "organisation_id",
                principalTable: "organisations",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_devices_organisations_organisation_id",
                table: "devices",
                column: "organisation_id",
                principalTable: "organisations",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_notifications_organisations_organisation_id",
                table: "notifications",
                column: "organisation_id",
                principalTable: "organisations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_users_organisations_organisation_id",
                table: "users",
                column: "organisation_id",
                principalTable: "organisations",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_deployment_campaigns_organisations_organisation_id",
                table: "deployment_campaigns");

            migrationBuilder.DropForeignKey(
                name: "fk_device_enrollment_tokens_organisations_organisation_id",
                table: "device_enrollment_tokens");

            migrationBuilder.DropForeignKey(
                name: "fk_device_groups_organisations_organisation_id",
                table: "device_groups");

            migrationBuilder.DropForeignKey(
                name: "fk_devices_organisations_organisation_id",
                table: "devices");

            migrationBuilder.DropForeignKey(
                name: "fk_notifications_organisations_organisation_id",
                table: "notifications");

            migrationBuilder.DropForeignKey(
                name: "fk_users_organisations_organisation_id",
                table: "users");

            migrationBuilder.DropTable(
                name: "anomaly_reviews");

            migrationBuilder.DropTable(
                name: "approval_requests");

            migrationBuilder.DropTable(
                name: "documents");

            migrationBuilder.DropTable(
                name: "model_evaluations");

            migrationBuilder.DropTable(
                name: "webhook_deliveries");

            migrationBuilder.DropTable(
                name: "organisations");

            migrationBuilder.DropTable(
                name: "webhook_connectors");

            migrationBuilder.DropIndex(
                name: "ix_users_organisation_id",
                table: "users");

            migrationBuilder.DropIndex(
                name: "ix_notifications_organisation_id",
                table: "notifications");

            migrationBuilder.DropIndex(
                name: "ix_devices_organisation_id",
                table: "devices");

            migrationBuilder.DropIndex(
                name: "ix_device_groups_organisation_id",
                table: "device_groups");

            migrationBuilder.DropIndex(
                name: "ix_device_enrollment_tokens_organisation_id",
                table: "device_enrollment_tokens");

            migrationBuilder.DropIndex(
                name: "ix_deployment_campaigns_organisation_id",
                table: "deployment_campaigns");

            migrationBuilder.DropColumn(
                name: "organisation_id",
                table: "users");

            migrationBuilder.DropColumn(
                name: "organisation_id",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "organisation_id",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "organisation_id",
                table: "device_groups");

            migrationBuilder.DropColumn(
                name: "organisation_id",
                table: "device_enrollment_tokens");

            migrationBuilder.DropColumn(
                name: "organisation_id",
                table: "deployment_campaigns");
        }
    }
}
