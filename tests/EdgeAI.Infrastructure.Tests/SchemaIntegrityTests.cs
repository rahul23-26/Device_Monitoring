using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EdgeAI.Infrastructure.Tests;

[Collection(DatabaseCollection.Name)]
public class SchemaIntegrityTests(TestDatabase db)
{
    private static readonly Guid X64 = Guid.Parse("c0000000-0000-7000-8000-000000000001");
    private static readonly Guid Arm64 = Guid.Parse("c0000000-0000-7000-8000-000000000002");

    private async Task MigrateAndSeedAsync()
    {
        await using var ctx = db.CreateContext();
        await ctx.Database.MigrateAsync();
        await db.RunSqlFileAsync("database/07_seed_data/001_permissions_roles.sql");
        await db.RunSqlFileAsync("database/07_seed_data/002_device_classes.sql");
        await db.RunSqlFileAsync("database/07_seed_data/003_system_configurations.sql");
        await db.RunSqlFileAsync("database/07_seed_data/100_demo_device_groups.sql");
    }

    [DatabaseFact]
    public async Task Migrations_apply_from_clean_and_leave_nothing_pending()
    {
        await MigrateAndSeedAsync();
        await using var ctx = db.CreateContext();
        Assert.Empty(await ctx.Database.GetPendingMigrationsAsync());
        Assert.Equal(36, await db.ScalarAsync<long>("SELECT count(*) FROM information_schema.tables WHERE table_schema='public' AND table_type = 'BASE TABLE' AND table_name <> '__ef_migrations_history'"));
        Assert.Equal("device_latest_telemetry", await db.ScalarAsync<string>("SELECT string_agg(table_name, ',') FROM information_schema.views WHERE table_schema='public'"));
    }

    [DatabaseFact]
    public async Task Exported_sql_script_is_idempotent_against_migrated_database()
    {
        await MigrateAndSeedAsync();
        var scripts = Directory.GetFiles(Path.Combine(TestDatabase.RepositoryRoot, "database", "08_migrations"), "*.sql").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        foreach (var script in scripts.Concat(scripts))
        {
            await db.RunSqlFileAsync("database/08_migrations/" + script);
        }

        // One script per migration, and running them again changes nothing.
        Assert.Equal((long)scripts.Count, await db.ScalarAsync<long>("SELECT count(*) FROM __ef_migrations_history"));
    }

    [DatabaseFact]
    public async Task Seed_scripts_are_idempotent_and_grant_expected_permissions()
    {
        await MigrateAndSeedAsync();
        await MigrateAndSeedAsync();

        Assert.Equal(16L, await db.ScalarAsync<long>("SELECT count(*) FROM permissions"));
        Assert.Equal(5L, await db.ScalarAsync<long>("SELECT count(*) FROM roles WHERE is_system"));
        Assert.Equal(16L, await db.ScalarAsync<long>("SELECT count(*) FROM role_permissions rp JOIN roles r ON r.id = rp.role_id WHERE r.name = 'Administrator'"));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM role_permissions rp JOIN roles r ON r.id = rp.role_id JOIN permissions p ON p.id = rp.permission_id WHERE r.name = 'Viewer' AND p.code NOT LIKE '%.read'"));
        Assert.Equal(2L, await db.ScalarAsync<long>("SELECT count(*) FROM device_classes"));
    }

    [DatabaseFact]
    public async Task Device_class_supported_formats_round_trip_as_text_array()
    {
        await MigrateAndSeedAsync();
        await using var ctx = db.CreateContext();
        var x64 = await ctx.DeviceClasses.SingleAsync(c => c.Code == "GATEWAY_X64");
        var arm = await ctx.DeviceClasses.SingleAsync(c => c.Code == "GATEWAY_ARM64");
        Assert.Equal([ModelFormat.Onnx, ModelFormat.Tflite], x64.SupportedFormats);
        Assert.Equal([ModelFormat.Onnx], arm.SupportedFormats);
        Assert.True(x64.SupportsLocalPythonRuntime);
        Assert.False(arm.SupportsLocalPythonRuntime);
    }

    [DatabaseFact]
    public async Task Device_code_is_unique_and_status_is_stored_as_text()
    {
        await MigrateAndSeedAsync();
        await using (var ctx = db.CreateContext())
        {
            ctx.Devices.Add(NewDevice("gw-001", X64));
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = db.CreateContext())
        {
            ctx.Devices.Add(NewDevice("gw-001", Arm64));
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
            Assert.IsType<PostgresException>(ex.InnerException);
            Assert.Equal("23505", ((PostgresException)ex.InnerException!).SqlState);
        }

        Assert.Equal("Offline", await db.ScalarAsync<string>("SELECT status FROM devices WHERE device_code = 'gw-001'"));
    }

    [DatabaseFact]
    public async Task Telemetry_batches_are_idempotent_on_device_and_batch_id()
    {
        await MigrateAndSeedAsync();
        Guid deviceId, versionId;
        await using (var ctx = db.CreateContext())
        {
            var user = NewUser();
            var device = NewDevice("gw-tel", X64);
            var model = NewModel(user.Id);
            var version = NewVersion(model.Id, user.Id);
            ctx.AddRange(user, device, model, version);
            await ctx.SaveChangesAsync();
            deviceId = device.Id;
            versionId = version.Id;
        }

        var batch = Guid.CreateVersion7();
        await using (var ctx = db.CreateContext())
        {
            ctx.InferenceTelemetry.Add(NewWindow(deviceId, versionId, batch));
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = db.CreateContext())
        {
            ctx.InferenceTelemetry.Add(NewWindow(deviceId, versionId, batch));
            await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        }

        // The ingestion path uses ON CONFLICT DO NOTHING; prove the index supports it.
        await using (var conn = new NpgsqlConnection(db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO inference_telemetry (device_id, model_version_id, batch_id, window_start, window_end, inference_count, success_count, failure_count, anomaly_count, latency_avg_ms, latency_p50_ms, latency_p95_ms, latency_max_ms, bytes_raw_input, bytes_uploaded) " +
                "VALUES (@d, @v, @b, now(), now(), 1, 1, 0, 0, 1, 1, 1, 1, 10, 1) ON CONFLICT (device_id, batch_id) DO NOTHING", conn);
            cmd.Parameters.AddWithValue("d", deviceId);
            cmd.Parameters.AddWithValue("v", versionId);
            cmd.Parameters.AddWithValue("b", batch);
            Assert.Equal(0, await cmd.ExecuteNonQueryAsync());
        }

        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM inference_telemetry"));
    }

    [DatabaseFact]
    public async Task Only_one_current_package_per_version()
    {
        await MigrateAndSeedAsync();
        await using var ctx = db.CreateContext();
        var user = NewUser();
        var model = NewModel(user.Id);
        var version = NewVersion(model.Id, user.Id);
        ctx.AddRange(user, model, version);
        ctx.ModelPackages.Add(NewPackage(version.Id, user.Id, isCurrent: true));
        await ctx.SaveChangesAsync();

        ctx.ModelPackages.Add(NewPackage(version.Id, user.Id, isCurrent: true));
        await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        ctx.ChangeTracker.Clear();

        ctx.ModelPackages.Add(NewPackage(version.Id, user.Id, isCurrent: false));
        await ctx.SaveChangesAsync();
    }

    [DatabaseFact]
    public async Task Campaign_check_constraints_and_version_restrict_delete_are_enforced()
    {
        await MigrateAndSeedAsync();
        await using var ctx = db.CreateContext();
        var user = NewUser();
        var model = NewModel(user.Id);
        var version = NewVersion(model.Id, user.Id);
        ctx.AddRange(user, model, version);
        await ctx.SaveChangesAsync();

        ctx.DeploymentCampaigns.Add(new DeploymentCampaign { Name = "bad", ModelVersionId = version.Id, CanaryPercent = 101, CreatedBy = user.Id });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        Assert.Equal("23514", ((PostgresException)ex.InnerException!).SqlState);
        ctx.ChangeTracker.Clear();

        ctx.DeploymentCampaigns.Add(new DeploymentCampaign { Name = "ok", ModelVersionId = version.Id, CanaryPercent = 10, CreatedBy = user.Id });
        await ctx.SaveChangesAsync();

        // Delete straight in the database (the change tracker would otherwise reject the severed required relationship client-side).
        var restrict = await Assert.ThrowsAsync<PostgresException>(() => ctx.ModelVersions.Where(v => v.Id == version.Id).ExecuteDeleteAsync());
        Assert.Contains(restrict.SqlState, new[] { "23503", "23001" }); // PostgreSQL 18 reports ON DELETE RESTRICT as 23001
    }

    [DatabaseFact]
    public async Task Campaign_row_version_detects_concurrent_update()
    {
        await MigrateAndSeedAsync();
        Guid campaignId;
        await using (var ctx = db.CreateContext())
        {
            var user = NewUser();
            var model = NewModel(user.Id);
            var version = NewVersion(model.Id, user.Id);
            var campaign = new DeploymentCampaign { Name = "c", ModelVersionId = version.Id, CreatedBy = user.Id };
            ctx.AddRange(user, model, version, campaign);
            await ctx.SaveChangesAsync();
            campaignId = campaign.Id;
        }

        await using var a = db.CreateContext();
        await using var b = db.CreateContext();
        var ca = await a.DeploymentCampaigns.SingleAsync(c => c.Id == campaignId);
        var cb = await b.DeploymentCampaigns.SingleAsync(c => c.Id == campaignId);
        ca.Status = CampaignStatus.Scheduled;
        await a.SaveChangesAsync();
        cb.Status = CampaignStatus.Cancelled;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => b.SaveChangesAsync());
    }

    private static User NewUser() => new()
    {
        Username = "u" + Guid.NewGuid().ToString("N")[..8], Email = Guid.NewGuid().ToString("N") + "@test.local",
        PasswordHash = "x", FullName = "Test User",
    };

    private static Device NewDevice(string code, Guid classId) => new() { DeviceCode = code, Name = code, DeviceClassId = classId };

    private static Model NewModel(Guid userId) => new() { Name = "m-" + Guid.NewGuid().ToString("N")[..8], TaskType = "anomaly-detection", CreatedBy = userId };

    private static ModelVersion NewVersion(Guid modelId, Guid userId) => new()
    {
        ModelId = modelId, Version = "1.0.0", Format = ModelFormat.Onnx, InputSpec = "[]", OutputSpec = "[]",
        FileObjectKey = "models/x.onnx", OriginalFileName = "x.onnx", ChecksumSha256 = new string('a', 64), CreatedBy = userId,
    };

    private static ModelPackage NewPackage(Guid versionId, Guid userId, bool isCurrent) => new()
    {
        ModelVersionId = versionId, PackageObjectKey = "packages/" + Guid.NewGuid().ToString("N"), Manifest = "{}",
        ManifestSha256 = new string('b', 64), PackageSha256 = new string('c', 64), SizeBytes = 1, IsCurrent = isCurrent, CreatedBy = userId,
    };

    private static InferenceTelemetry NewWindow(Guid deviceId, Guid versionId, Guid batchId) => new()
    {
        DeviceId = deviceId, ModelVersionId = versionId, BatchId = batchId,
        WindowStart = DateTimeOffset.UtcNow.AddSeconds(-10), WindowEnd = DateTimeOffset.UtcNow,
        InferenceCount = 10, SuccessCount = 10, BytesRawInput = 1000, BytesUploaded = 100,
    };
}
