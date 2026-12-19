// Writes database/02_tables, 03_indexes, 04_constraints, 06_views, 08_migrations/baseline and 09_validation from the
// catalog of a migrated database, so the readable scripts cannot differ from the schema the API uses.
//   node scripts/export-database-scripts.mjs "postgresql://postgres@localhost:5433/edgeai_export"
// The database must have been created by the EF Core migrations (start the API on it, or run 08_migrations).
// PSQL: path of psql when it is not on the PATH. The test StructuredScriptsTests compares the result with the migrations.
import { execFileSync } from 'node:child_process';
import { mkdirSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const connection = process.argv[2];
if (!connection) {
  console.error('usage: node scripts/export-database-scripts.mjs <connection URI of a migrated database>');
  process.exit(1);
}
const root = join(dirname(fileURLToPath(import.meta.url)), '..', 'database');
const HISTORY = '__ef_migrations_history';

const query = (sql) => JSON.parse(execFileSync(process.env.PSQL ?? 'psql', ['-X', '-q', '-A', '-t', '-v', 'ON_ERROR_STOP=1', '-d', connection], {
  input: `set client_encoding to utf8; select coalesce(json_agg(r), '[]') from (${sql}) r;`, encoding: 'utf8', maxBuffer: 1 << 26,
}));

// Every table belongs to exactly one file; a new table that is missing here stops the export.
const FILES = [
  ['001_organisations', 'Customers or sites whose devices, users and rollouts are kept apart.', ['organisations']],
  ['002_users', 'Accounts and their sessions. Passwords and refresh tokens are stored as hashes only.', ['users', 'refresh_tokens']],
  ['003_roles_permissions', 'Who may do what: permissions are collected in roles, roles are given to users.', ['roles', 'permissions', 'role_permissions', 'user_roles']],
  ['004_model_registry', 'ModelRegistry: one row per AI model.', ['models']],
  ['005_model_versions', 'Versions of a model with their checksum, and their test results. The file itself is in object storage.', ['model_versions', 'model_evaluations']],
  ['006_model_packages', 'Signed packages of a version: storage reference, SHA-256 and signature. No binaries in the database.', ['model_packages', 'model_signatures']],
  ['007_device_registry', 'DeviceRegistry: device classes, devices and the one-time tokens they register with.', ['device_classes', 'devices', 'device_enrollment_tokens']],
  ['008_device_groups', 'Groups a rollout is sent to.', ['device_groups', 'device_group_mapping']],
  ['009_device_certificates', 'Client certificates issued to devices. Private keys never leave the device.', ['device_certificates']],
  ['010_device_model_compatibility', 'Which device classes can run which model version.', ['device_model_compatibility']],
  ['011_deployment_campaigns', 'Rollouts: what is sent to whom, the canary share and health limits, and the approval by a second person.', ['deployment_campaigns', 'deployment_campaign_groups', 'approval_requests']],
  ['012_deployment_targets', 'State of a rollout on each device, including the version to go back to.', ['deployment_targets']],
  ['013_deployment_history', 'Every state change of a rollout and its devices.', ['deployment_history']],
  ['014_rollback_history', 'Rollbacks with cause, start and end; the source of the recovery time.', ['rollback_history']],
  ['015_inference_telemetry', 'Aggregated inference results of the devices with the origin of their data, and the human review of anomalies.', ['inference_telemetry', 'anomaly_reviews']],
  ['016_device_telemetry', 'CPU, memory, disk and network samples of the devices.', ['device_telemetry']],
  ['017_model_drift_metrics', 'Comparison of recent model input with the training data.', ['model_drift_metrics']],
  ['018_notifications', 'Alerts for users, and their delivery to other systems.', ['notifications', 'webhook_connectors', 'webhook_deliveries']],
  ['019_audit_logs', 'Who did what and when.', ['audit_logs']],
  ['020_system_configurations', 'Settings that can be changed while the platform runs. References to secrets only, never secrets.', ['system_configurations']],
  ['021_documents', 'Files attached to models, devices and rollouts; the content is in object storage.', ['documents']],
  ['022_assistant_requests', 'Use and cost of the AI assistant.', ['assistant_requests']],
  ['023_projects', 'Customer projects and the devices in them. A device can be in several projects, each with its own site and place.', ['projects', 'project_devices']],
  ['024_device_taxonomy', 'Device categories, types and manufacturers. Configurable data, not fixed in the application.', ['device_categories', 'device_types', 'manufacturers']],
  ['025_device_relationships', 'Which device is read by which gateway, and which device is part of another.', ['device_relationships', 'gateways', 'gateway_sync_history']],
  ['026_device_capabilities', 'Known facts about a device with their origin and time, and the protocols it speaks.', ['device_capabilities', 'device_protocols']],
  ['027_device_integration', 'How a device without the agent is read (adapter and settings, never secrets) and the state of that connection.', ['device_adapter_configurations', 'device_connections']],
  ['028_device_readings', 'Canonical telemetry envelope: one row per metric value of any device, and the health history built from it.', ['device_readings', 'device_health_history']],
  ['029_errors', 'Errors of devices, runtimes and adapters in one common form, with the original text of the device.', ['device_errors', 'adapter_errors']],
  ['030_model_inspection', 'What the ONNX file of a model version contains, and the result of its validation.', ['model_metadata', 'model_inputs', 'model_outputs', 'model_validation_results']],
  ['031_model_device_compatibility', 'Result of the compatibility check of a model version for one device, with every reason.', ['model_device_compatibility']],
  ['032_device_input_mappings', 'How the readings of a device become the input of a model.', ['device_input_mappings']],
  ['033_automatic_training', 'Automatic training: the readings each device sends for its dataset, and every training run with its test result and the model it produced.', ['training_datasets', 'training_readings', 'training_runs']],
];

const columns = query(`
  select c.relname as "table", a.attname as name, format_type(a.atttypid, a.atttypmod) as type, a.attnotnull as required, a.attidentity as identity,
         pg_get_expr(d.adbin, d.adrelid) as "default", col_description(c.oid, a.attnum) as comment, obj_description(c.oid, 'pg_class') as table_comment
  from pg_class c join pg_attribute a on a.attrelid = c.oid left join pg_attrdef d on d.adrelid = c.oid and d.adnum = a.attnum
  where c.relnamespace = 'public'::regnamespace and c.relkind = 'r' and c.relname <> '${HISTORY}' and a.attnum > 0 and not a.attisdropped
  order by c.relname, a.attnum`);
const constraints = query(`
  select conrelid::regclass::text as "table", conname as name, contype as kind, pg_get_constraintdef(oid) as definition, confrelid::regclass::text as target
  from pg_constraint where connamespace = 'public'::regnamespace and conrelid::regclass::text <> '${HISTORY}' and contype in ('p', 'f', 'u', 'c')
  order by 1, case contype when 'p' then 0 else 1 end, conname`);
const indexes = query(`
  select t.relname as "table", i.relname as name, pg_get_indexdef(x.indexrelid) as definition, x.indisunique as "unique", pg_get_expr(x.indpred, x.indrelid) is not null as partial
  from pg_index x join pg_class i on i.oid = x.indexrelid join pg_class t on t.oid = x.indrelid
  where t.relnamespace = 'public'::regnamespace and t.relname <> '${HISTORY}' and not exists (select from pg_constraint c where c.conindid = x.indexrelid and c.contype in ('p', 'u'))
  order by t.relname, i.relname`);
const views = query(`select c.relname as name, pg_get_viewdef(c.oid, true) as definition, obj_description(c.oid, 'pg_class') as comment
  from pg_class c where c.relnamespace = 'public'::regnamespace and c.relkind = 'v' order by 1`);
const migrations = query(`select * from ${HISTORY} order by 1`);

const tables = [...new Set(columns.map((c) => c.table))];
const listed = FILES.flatMap(([, , names]) => names);
const problems = [...tables.filter((t) => !listed.includes(t)).map((t) => `${t} is in no file`), ...listed.filter((t) => !tables.includes(t)).map((t) => `${t} does not exist`)];
if (problems.length) throw new Error('FILES does not match the database: ' + problems.join('; '));

const text = (value) => `'${value.replaceAll("'", "''")}'`;
// PostgreSQL prints "status IN ('A', 'B')" on a varchar column as "(status)::text = ANY ((ARRAY['A'::character varying, ...])::text[])".
// Read back, that text gives a different (equal in meaning) expression, so the catalogs would no longer compare equal.
// The original form is written instead. StructuredScriptsTests fails if any other expression does not survive the round trip.
const original = (sql) => sql.replace(/\((\w+)\)::text = ANY \(\(ARRAY\[((?:'[^']*'::character varying(?:, )?)+)\]\)::text\[\]\)/g,
  (_, column, values) => `${column} IN (${values.replaceAll('::character varying', '')})`);
const list = (items, each) => items.map(each).join(',\n');
const write = (file, purpose, body) => {
  mkdirSync(dirname(join(root, file)), { recursive: true });
  writeFileSync(join(root, file), `-- ${purpose}\n-- Generated by scripts/export-database-scripts.mjs; change the EF Core model and export again. Safe to repeat.\n\n${body.trim()}\n`);
};
const transaction = (body) => `BEGIN;\n\n${body.trim()}\n\nCOMMIT;`;

function table(name) {
  const own = columns.filter((c) => c.table === name);
  const width = Math.max(...own.map((c) => c.name.length)), typeWidth = Math.max(...own.map((c) => c.type.length));
  const lines = own.map((c) => {
    const rule = [c.required ? 'NOT NULL' : 'NULL', c.identity === 'a' && 'GENERATED ALWAYS AS IDENTITY', c.identity === 'd' && 'GENERATED BY DEFAULT AS IDENTITY', c.default && `DEFAULT ${c.default}`].filter(Boolean).join(' ');
    return `    ${c.name.padEnd(width)} ${c.type.padEnd(typeWidth)} ${rule}`;
  });
  for (const c of constraints.filter((c) => c.table === name && c.kind === 'p')) lines.push(`    CONSTRAINT ${c.name} ${c.definition}`);
  const comments = [own[0].table_comment && `COMMENT ON TABLE ${name} IS ${text(own[0].table_comment)};`, ...own.filter((c) => c.comment).map((c) => `COMMENT ON COLUMN ${name}.${c.name} IS ${text(c.comment)};`)].filter(Boolean);
  return [`CREATE TABLE IF NOT EXISTS ${name} (\n${lines.join(',\n')}\n);`, ...comments].join('\n');
}

for (const folder of ['02_tables', '03_indexes', '04_constraints', '06_views', '08_migrations/baseline', '09_validation']) {
  mkdirSync(join(root, folder), { recursive: true });
  for (const old of readdirSync(join(root, folder)).filter((f) => f.endsWith('.sql'))) rmSync(join(root, folder, old));
}
for (const [file, purpose, names] of FILES) write(`02_tables/${file}.sql`, purpose, transaction(names.map(table).join('\n\n')));

write('03_indexes/create_indexes.sql', 'Indexes for searches, foreign keys and time ranges, and the unique rules. Primary keys have theirs already.', transaction(
  tables.filter((t) => indexes.some((i) => i.table === t)).map((t) => `-- ${t}\n` + indexes.filter((i) => i.table === t)
    .map((i) => original(i.definition).replace(/^CREATE (UNIQUE )?INDEX /, 'CREATE $1INDEX IF NOT EXISTS ').replace(' ON public.', ' ON ') + ';').join('\n')).join('\n\n')));

write('04_constraints/create_constraints.sql', 'Foreign keys and further rules, added after all tables exist.', transaction(
  constraints.filter((c) => c.kind !== 'p').map((c) => `DO $$ BEGIN
    IF NOT EXISTS (SELECT FROM pg_constraint WHERE conname = ${text(c.name)} AND conrelid = '${c.table}'::regclass) THEN
        ALTER TABLE ${c.table} ADD CONSTRAINT ${c.name} ${original(c.definition)};
    END IF;
END $$;`).join('\n\n')));

write('06_views/dashboard_views.sql', 'Views the API reads.', transaction(views.map((v) =>
  `CREATE OR REPLACE VIEW ${v.name} AS\n${v.definition.trim()}${v.comment ? `\nCOMMENT ON VIEW ${v.name} IS ${text(v.comment)};` : ''}`).join('\n\n')));

const keys = Object.keys(migrations[0]);
write('08_migrations/baseline/mark_migrations_applied.sql',
  'Run after 02 to 06: tells EF Core that these scripts already contain the migrations below, so the API does not try to create the tables again.', transaction(
    `CREATE TABLE IF NOT EXISTS ${HISTORY} (\n    migration_id    character varying(150) NOT NULL,\n    product_version character varying(32)  NOT NULL,\n    CONSTRAINT pk___ef_migrations_history PRIMARY KEY (migration_id)\n);\n\n`
    + `INSERT INTO ${HISTORY} (${keys.join(', ')}) VALUES\n${list(migrations, (m) => `    (${keys.map((k) => text(m[k])).join(', ')})`)}\nON CONFLICT (migration_id) DO NOTHING;`));

// Each check names what is missing and fails, so psql with ON_ERROR_STOP=1 returns an error code.
const check = (what, count, values, missing) => `DO $$
DECLARE missing text;
BEGIN
    SELECT string_agg(e.name, ', ' ORDER BY e.name) INTO missing
    FROM (VALUES\n${values}\n    ) AS e(name)
    WHERE ${missing};
    IF missing IS NOT NULL THEN
        RAISE EXCEPTION 'Missing ${what}: %', missing;
    END IF;
    RAISE NOTICE 'OK: all ${count} ${what} exist';
END $$;`;
write('09_validation/verify_tables.sql', 'Checks that every table and view exists. Changes nothing.',
  check('tables and views', tables.length + views.length, list([...tables, ...views.map((v) => v.name)], (t) => `        (${text(t)})`), "to_regclass('public.' || e.name) IS NULL"));
write('09_validation/verify_indexes.sql', 'Checks that every index exists and is usable. Changes nothing.',
  check('indexes', indexes.length, list(indexes, (i) => `        (${text(i.name)})`), "NOT EXISTS (SELECT FROM pg_index x JOIN pg_class c ON c.oid = x.indexrelid WHERE c.relname = e.name AND c.relnamespace = 'public'::regnamespace AND x.indisvalid)"));
const foreign = constraints.filter((c) => c.kind === 'f');
write('09_validation/verify_relationships.sql', 'Checks that every foreign key exists and has been validated against the data. Changes nothing.',
  check('foreign keys', foreign.length, list(foreign, (c) => `        (${text(c.name)})`), "NOT EXISTS (SELECT FROM pg_constraint c WHERE c.conname = e.name AND c.contype = 'f' AND c.convalidated AND c.connamespace = 'public'::regnamespace)"));
console.log(`${tables.length} tables, ${indexes.length} indexes, ${constraints.length} constraints, ${views.length} view(s), ${migrations.length} migrations`);
