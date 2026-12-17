# database/

| Folder | Content |
|--------|---------|
| `migrations/` | Idempotent SQL exported from the EF Core migrations in `src/EdgeAI.Infrastructure/Persistence/Migrations`. Apply with psql, or let the API apply migrations at start-up (`Database:MigrateOnStartup=true`, dev profile only). |
| `seed-data/` | Idempotent seed scripts, numbered in execution order. `0xx` are required in every environment; `1xx` are demo data. |

## Apply manually

```
for f in database/migrations/*.sql; do psql "$EDGEAI_DB_CONNECTION" -v ON_ERROR_STOP=1 -f "$f"; done
for f in database/seed-data/0*.sql; do psql "$EDGEAI_DB_CONNECTION" -v ON_ERROR_STOP=1 -f "$f"; done
```

## Regenerate the SQL script after adding a migration

```
dotnet ef migrations add <Name> -p src/EdgeAI.Infrastructure -o Persistence/Migrations
dotnet ef migrations script <PreviousMigration> <Name> --idempotent -p src/EdgeAI.Infrastructure -o database/migrations/000N_<name>.sql
```

Every script is checked before commit for bare `NULL` comparisons and `$n` placeholders (DBeaver parameter
processing can replace `$1` with `NULL` when a file is saved from its editor). Run scripts with psql or with
DBeaver parameter processing disabled.
