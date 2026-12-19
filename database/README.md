# database/

PostgreSQL schema of the platform as plain SQL. Devices never connect to the database; only the .NET API does.

Tested on PostgreSQL 17.5 (local) with the automated tests. The containers use PostgreSQL 18; the scripts use nothing
that is specific to one of the two.

| Folder | Content | Written by |
|--------|---------|------------|
| `01_database_setup/` | Login role and empty database, database defaults (UTC, lock timeout) | hand |
| `02_tables/` | One file per subject, 61 tables in 33 files, columns and primary keys only | generated |
| `03_indexes/` | 163 indexes, including the unique rules and the BRIN indexes on time columns | generated |
| `04_constraints/` | 111 foreign keys and 7 check rules, added after all tables exist | generated |
| `06_views/` | `device_latest_telemetry`: newest resource sample of each device | generated |
| `07_seed_data/` | `0xx`: permissions, roles, device classes, settings (needed everywhere). `1xx`: demo groups | hand |
| `08_migrations/` | The EF Core migrations as SQL, for upgrading an existing database; `baseline/` for a new one | generated |
| `09_validation/` | Checks that every table, view, index and foreign key exists; change nothing | generated |

There is no `05_functions/`: the schema has no functions, procedures or triggers. The rules live in the .NET
application layer and in the constraints.

"Generated" means: written by `scripts/export-database-scripts.mjs` from the catalog of a migrated database. Do not
edit those files; change the EF Core model, add a migration and export again (see below). The test
`StructuredScriptsTests` fails when the numbered scripts and the migrations give different schemas.

All scripts can be run again without harm: they create what is missing and leave the rest. None of them drops a
table, a column or data.

## New database

Run as a PostgreSQL administrator. The role gets no password from a file; you type it at the prompt.

```bash
psql -h localhost -U postgres -d postgres -v ON_ERROR_STOP=1 -f database/01_database_setup/001_create_role_and_database.sql
psql -h localhost -U postgres -d postgres -c "\password edgeai_app"
psql -h localhost -U postgres -d edgeai_dev -v ON_ERROR_STOP=1 -f database/01_database_setup/002_session_defaults.sql
```

Then either start the API with `Database:MigrateOnStartup=true` and `Database:SeedOnStartup=true` (the development
profile does this), or run the scripts in this order as `edgeai_app`:

```bash
export PGHOST=localhost PGUSER=edgeai_app PGDATABASE=edgeai_dev
for f in database/02_tables/*.sql database/03_indexes/*.sql database/04_constraints/*.sql database/06_views/*.sql \
         database/08_migrations/baseline/*.sql database/07_seed_data/0*.sql; do
  psql -v ON_ERROR_STOP=1 -f "$f" || break
done
for f in database/09_validation/*.sql; do psql -v ON_ERROR_STOP=1 -f "$f"; done
```

PowerShell:

```powershell
$env:PGHOST = 'localhost'; $env:PGUSER = 'edgeai_app'; $env:PGDATABASE = 'edgeai_dev'
$folders = '02_tables', '03_indexes', '04_constraints', '06_views', '08_migrations\baseline'
$files = @($folders | ForEach-Object { Get-ChildItem "database\$_\*.sql" | Sort-Object Name }) + @(Get-ChildItem database\07_seed_data\0*.sql | Sort-Object Name)
foreach ($f in $files) { psql -v ON_ERROR_STOP=1 -f $f.FullName; if ($LASTEXITCODE -ne 0) { break } }
Get-ChildItem database\09_validation\*.sql | ForEach-Object { psql -v ON_ERROR_STOP=1 -f $_.FullName }
```

`08_migrations/baseline/mark_migrations_applied.sql` records the migrations as applied, so the API finds nothing left
to do on a database installed this way. Each validation script prints `OK: all N ... exist` or stops with the names of
what is missing (exit code 3).

`07_seed_data/100_demo_device_groups.sql` is demo data; leave it out in real operation.

## Existing database

```bash
for f in database/08_migrations/0*.sql; do psql -v ON_ERROR_STOP=1 -f "$f" || break; done
for f in database/07_seed_data/0*.sql; do psql -v ON_ERROR_STOP=1 -f "$f" || break; done
```

Each migration script checks `__ef_migrations_history` and skips what is already there. The seed scripts add new
settings and never overwrite a value somebody changed. History: `08_migrations/migration_history.md`.

## After a change of the model

```bash
dotnet ef migrations add <Name> -p src/EdgeAI.Infrastructure -o Persistence/Migrations
dotnet ef migrations script <PreviousMigration> <Name> --idempotent -p src/EdgeAI.Infrastructure -o database/08_migrations/000N_<name>.sql
# a scratch database with all migrations, then the export
psql -d postgres -c "create database edgeai_export"
for f in database/08_migrations/0*.sql; do psql -d edgeai_export -v ON_ERROR_STOP=1 -f "$f"; done
node scripts/export-database-scripts.mjs "postgresql://postgres@localhost:5432/edgeai_export"
psql -d postgres -c "drop database edgeai_export"
```

A new table must be added to the `FILES` list in the export script (it stops otherwise) and to the table lists in
`tests/EdgeAI.Infrastructure.Tests`. Add a line to `08_migrations/migration_history.md`.

## Running the scripts from DBeaver

Every script is checked by `ModelSnapshotTests` for comparisons with a bare `NULL` and for `$1`-style placeholders
(DBeaver's parameter processing replaces `$1` by `NULL` when a file is saved from its editor). None of the scripts
contains either. `01_database_setup/001_create_role_and_database.sql` needs psql (`\gexec`); the others run in any
client. For safety run them with psql, or in DBeaver with Preferences → SQL Processing → Parameters → parameter
processing off.
