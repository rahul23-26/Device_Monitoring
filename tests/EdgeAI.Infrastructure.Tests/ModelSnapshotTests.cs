using EdgeAI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Infrastructure.Tests;

/// <summary>Runs without a database: guards that the EF model and the committed migration never drift apart.</summary>
public class ModelSnapshotTests
{
    [Fact]
    public void Model_has_no_pending_changes_relative_to_last_migration()
    {
        var options = new DbContextOptionsBuilder<EdgeAiDbContext>();
        EdgeAiDbContextOptions.Configure(options, "Host=localhost;Database=unused;Username=u;Password=p");
        using var context = new EdgeAiDbContext(options.Options);

        Assert.False(context.Database.HasPendingModelChanges(), "Run `dotnet ef migrations add` and export database/08_migrations and run scripts/export-database-scripts.mjs.");
    }

    [Fact]
    public void All_spec_tables_are_mapped_with_expected_names()
    {
        var options = new DbContextOptionsBuilder<EdgeAiDbContext>();
        EdgeAiDbContextOptions.Configure(options, "Host=localhost;Database=unused;Username=u;Password=p");
        using var context = new EdgeAiDbContext(options.Options);

        var tables = context.Model.GetEntityTypes().Select(e => e.GetTableName()).Where(t => t is not null).ToHashSet(StringComparer.Ordinal);
        string[] expected =
        [
            "users", "roles", "permissions", "user_roles", "role_permissions", "refresh_tokens",
            "models", "model_versions", "model_packages", "model_signatures", "device_model_compatibility",
            "device_classes", "devices", "device_groups", "device_group_mapping", "device_certificates", "device_enrollment_tokens",
            "deployment_campaigns", "deployment_campaign_groups", "deployment_targets", "deployment_history", "rollback_history",
            "inference_telemetry", "device_telemetry", "model_drift_metrics",
            "notifications", "audit_logs", "system_configurations",
            "organisations", "approval_requests", "anomaly_reviews", "model_evaluations", "webhook_connectors", "webhook_deliveries", "documents",
            "assistant_requests",
            "projects", "project_devices", "device_categories", "device_types", "manufacturers", "device_relationships", "gateways", "gateway_sync_history",
            "device_capabilities", "device_protocols", "device_adapter_configurations", "device_connections", "device_readings", "device_health_history",
            "device_errors", "adapter_errors", "model_metadata", "model_inputs", "model_outputs", "model_validation_results", "model_device_compatibility", "device_input_mappings", "training_datasets", "training_readings", "training_runs",
        ];
        foreach (var name in expected)
        {
            Assert.Contains(name, tables);
        }

        Assert.Equal(expected.Length, tables.Count);
    }

    [Fact]
    public void Exported_sql_script_contains_every_table_and_no_dbeaver_null_trap()
    {
        var script = File.ReadAllText(Path.Combine(TestDatabase.RepositoryRoot, "database", "08_migrations", "0001_initial_schema.sql"));
        Assert.Equal(29, System.Text.RegularExpressions.Regex.Count(script, @"CREATE TABLE")); // 28 + migrations history
        foreach (var file in Directory.GetFiles(Path.Combine(TestDatabase.RepositoryRoot, "database"), "*.sql", SearchOption.AllDirectories))
        {
            var sql = File.ReadAllText(file);
            Assert.DoesNotMatch(@"(?i)(>|<|>=|<=|<>|!=|[^:]=)\s*NULL\b", sql);
            Assert.DoesNotMatch(@"\$[0-9]", sql);
        }
    }
}
