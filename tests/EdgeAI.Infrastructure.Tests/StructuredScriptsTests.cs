using EdgeAI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Infrastructure.Tests;

/// <summary>
/// The numbered folders in database/ are a second way to create the schema. They must give exactly the schema of the
/// EF Core migrations, or a database installed by hand would differ from the one the API was tested on.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class StructuredScriptsTests(TestDatabase db)
{
    private static readonly string[] SchemaFolders = ["02_tables", "03_indexes", "04_constraints", "06_views", "08_migrations/baseline"];

    // Everything the scripts are responsible for, as text: columns, constraints, indexes, views and comments.
    private const string Catalog = """
        SELECT string_agg(line, E'\n' ORDER BY line) FROM (
            SELECT format('column %s.%s %s notnull=%s identity=%s default=%s', c.relname, a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull, a.attidentity, coalesce(pg_get_expr(d.adbin, d.adrelid), '-')) AS line
            FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid LEFT JOIN pg_attrdef d ON d.adrelid = c.oid AND d.adnum = a.attnum
            WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped
            UNION ALL
            SELECT format('constraint %s.%s %s', conrelid::regclass, conname, pg_get_constraintdef(oid)) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND conrelid <> 0
            UNION ALL
            SELECT format('index %s', pg_get_indexdef(x.indexrelid)) FROM pg_index x JOIN pg_class i ON i.oid = x.indexrelid WHERE i.relnamespace = 'public'::regnamespace
            UNION ALL
            SELECT format('view %s %s', c.relname, pg_get_viewdef(c.oid, true)) FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'v'
            UNION ALL
            SELECT format('comment %s.%s %s', c.relname, d.objsubid, d.description) FROM pg_description d JOIN pg_class c ON c.oid = d.objoid AND d.classoid = 'pg_class'::regclass WHERE c.relnamespace = 'public'::regnamespace
        ) lines
        """;

    private static IEnumerable<string> Scripts(params string[] folders) => folders.SelectMany(folder =>
        Directory.GetFiles(Path.Combine(TestDatabase.RepositoryRoot, "database", folder), "*.sql").Order(StringComparer.Ordinal)
            .Select(file => $"database/{folder}/{Path.GetFileName(file)}"));

    [DatabaseFact]
    public async Task Numbered_scripts_create_the_schema_of_the_migrations_and_can_be_repeated()
    {
        await using (var migrated = db.CreateContext())
        {
            await migrated.Database.MigrateAsync();
        }

        var expected = await db.ScalarAsync<string>(Catalog);
        var byScripts = await db.CreateEmptyDatabaseAsync();
        foreach (var script in Scripts(SchemaFolders))
        {
            await db.RunSqlFileAsync(script, byScripts);
        }

        Assert.Equal(expected, await db.ScalarAsync<string>(Catalog, byScripts));

        // A second run, and the seed data twice, change nothing and fail nowhere.
        foreach (var script in Scripts(SchemaFolders).Concat(Scripts("07_seed_data")).Concat(Scripts("07_seed_data")))
        {
            await db.RunSqlFileAsync(script, byScripts);
        }

        Assert.Equal(expected, await db.ScalarAsync<string>(Catalog, byScripts));
        Assert.Equal("true", await db.ScalarAsync<string>("SELECT value FROM system_configurations WHERE key = 'simulation.allowed'", byScripts));

        // The API finds nothing left to migrate on a database installed by hand.
        var options = new DbContextOptionsBuilder<EdgeAiDbContext>();
        EdgeAiDbContextOptions.Configure(options, byScripts);
        await using var installed = new EdgeAiDbContext(options.Options);
        Assert.Empty(await installed.Database.GetPendingMigrationsAsync());
        Assert.Equal(await installed.Database.GetAppliedMigrationsAsync(), installed.Database.GetMigrations());
    }

    [DatabaseFact]
    public async Task Validation_scripts_pass_on_a_complete_schema_and_name_what_is_missing()
    {
        var database = await db.CreateEmptyDatabaseAsync();
        foreach (var script in Scripts(SchemaFolders).Concat(Scripts("09_validation")))
        {
            await db.RunSqlFileAsync(script, database);
        }

        await db.ScalarAsync<int>("DROP VIEW device_latest_telemetry; DROP INDEX ix_audit_logs_action; ALTER TABLE devices DROP CONSTRAINT fk_devices_device_classes_device_class_id; SELECT 1", database);
        var view = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.RunSqlFileAsync("database/09_validation/verify_tables.sql", database));
        var index = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.RunSqlFileAsync("database/09_validation/verify_indexes.sql", database));
        var key = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.RunSqlFileAsync("database/09_validation/verify_relationships.sql", database));
        Assert.Contains("device_latest_telemetry", view.MessageText);
        Assert.Contains("ix_audit_logs_action", index.MessageText);
        Assert.Contains("fk_devices_device_classes_device_class_id", key.MessageText);
    }

    [Fact]
    public void Every_table_of_the_model_has_its_script_and_no_script_is_one_large_file()
    {
        var options = new DbContextOptionsBuilder<EdgeAiDbContext>();
        EdgeAiDbContextOptions.Configure(options, "Host=localhost;Database=unused;Username=u;Password=p");
        using var context = new EdgeAiDbContext(options.Options);
        var tableScripts = Scripts("02_tables").Select(s => File.ReadAllText(Path.Combine(TestDatabase.RepositoryRoot, s))).ToList();

        foreach (var table in context.Model.GetEntityTypes().Select(e => e.GetTableName()).Where(t => t is not null))
        {
            Assert.Single(tableScripts, s => s.Contains($"CREATE TABLE IF NOT EXISTS {table} (", StringComparison.Ordinal));
        }

        Assert.All(tableScripts, s => Assert.InRange(System.Text.RegularExpressions.Regex.Count(s, "CREATE TABLE"), 1, 4));
        Assert.All(Scripts("02_tables", "03_indexes", "04_constraints", "06_views", "08_migrations/baseline", "09_validation"), s =>
            Assert.DoesNotMatch(@"(?i)\bDROP\s+(TABLE|COLUMN|DATABASE|SCHEMA)\b|\bTRUNCATE\b|\bDELETE\s+FROM\b", File.ReadAllText(Path.Combine(TestDatabase.RepositoryRoot, s))));
    }
}
