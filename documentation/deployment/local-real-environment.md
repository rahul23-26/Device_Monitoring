# Local installation with a real database and a real device

One machine, no Docker: your own PostgreSQL server, the API with the console, an MQTT broker, and the edge agent
running on the same machine as a **real device** that measures the machine itself. Nothing in this installation
generates data.

Every command below was run on 18 Dec 2026 on Windows 11 (Git Bash) with PostgreSQL 17.5, from an empty folder and an
empty database to a rolled-out model; the results are in the
[real-environment test report](../testing/real-environment-test-report.md). The scripts are plain bash and use no
Windows-only tool, but they were not run on Linux by the project team.

For a server, use the [deployment guide](deployment-guide.md) (Docker Compose with PostgreSQL 18 and Mosquitto).

## What you need

| | Version | Check |
|---|---------|-------|
| .NET SDK | 10.0 | `dotnet --version` |
| PostgreSQL server and `psql` | 17 or 18; `psql` 15 or newer | `psql --version` |
| Node.js | 22 or newer (the scripts read JSON with it; the console build needs it) | `node --version` |
| OpenSSL, curl, bash | any current (Git for Windows contains all three) | `openssl version` |

You also need an administrator account on the PostgreSQL server (usually `postgres`). Its password is asked by `psql`
or taken from `PGPASSWORD` or a pgpass file; it is never written to a file of this project.

**Use a database of its own.** The scripts create a new database and a new login role. Do not point them at a database
of another product.

## The steps

Run everything from the root of the repository. On Windows use Git Bash.

### 1. Settings

```bash
cp .env.example .env          # then edit: EDGEAI_HOME, PGHOST, PGPORT, PG_ADMIN_USER, APP_DB, APP_ROLE, DEVICE_CODE
set -a; . ./.env; set +a      # repeat in every new terminal
```

`.env` holds no secret. If `psql` is not on the PATH, set `PSQL`, for example
`PSQL="C:/Program Files/PostgreSQL/18/bin/psql.exe"`.

### 2. Folders, certificate, secrets, database

```bash
scripts/local/setup.sh
```

It creates, and on a second run leaves alone:

- `$EDGEAI_HOME` with folders for certificates, keys, model files, logs and programs;
- a TLS certificate for `EDGEAI_HOST` (`tls/server.pem`);
- random secrets in `$EDGEAI_HOME/run.env`: sign-in key, first password of `admin`, database password; and
  `broker.password`. They are not printed. To see the first admin password: `grep ADMIN_PASSWORD "$EDGEAI_HOME/run.env"`;
- the login role `APP_ROLE` and the empty database `APP_DB` (script `database/01_database_setup/001_...`), the role's
  password, and the database defaults (UTC, lock timeout; script `002_...`).

Expected last line: `prepared: <folder>, database edgeai_dev on localhost:5432, role edgeai_app`.

### 3. Schema

Nothing to do: the API creates the tables at its first start (step 5) from the EF Core migrations and loads the
reference data (permissions, roles, device classes, settings).

To install the schema from the SQL scripts instead, for example where a database administrator must run them, follow
[database/README.md](../../database/README.md) and start the platform with `MIGRATE=false` in step 5. Both ways give
the same schema; the test `StructuredScriptsTests` compares them.

### 4. Programs

```bash
scripts/local/build.sh              # API, edge agent, broker, model tool -> $EDGEAI_HOME/bin
(cd frontend/edge-ai-dashboard && npm ci && npx ng build)      # the console; needs the frontend folder (branch main)
```

### 5. Platform

```bash
scripts/local/start-platform.sh     # keeps running; use a terminal of its own
```

Check in another terminal:

```bash
curl -k https://localhost:9443/health/ready          # Healthy
```

On the very first start the log shows two lines `Failed executing DbCommand ... __ef_migrations_history`. That is the
question whether the database already has a schema; it has none yet, and the next line applies the migrations.

Console: `https://localhost:9443/`, user `admin`. The browser warns about the certificate, because it was made on
this machine in step 2. The indicator in the top bar shows **NO DEVICE CONNECTED**.

### 6. Broker

```bash
scripts/local/start-broker.sh       # keeps running; use a terminal of its own
```

Expected: `devices: mqtts://127.0.0.1:9883 (certificate of 'EdgeAI Device CA' required); platform: mqtt://127.0.0.1:9884`
and a few seconds later `platform connected as edgeai-api-bridge-<machine>`.

This is the development broker of the project (`tools/EdgeAI.DevBroker`), with the same access rules as the Mosquitto
configuration of the server installation, see [MQTT topics](../api/mqtt-topics.md). Without a broker
(`MQTT=off scripts/local/start-platform.sh`) devices use HTTPS only.

### 7. Enrol the device

```bash
scripts/local/enrol-device.sh       # one-time token -> $EDGEAI_HOME/agent/enrollment.token
```

The same in the console: Devices, Add Device.

### 8. Edge agent

```bash
scripts/local/start-agent.sh        # keeps running; use a terminal of its own
```

At the first start the agent creates its key, registers with the token and receives its certificate. From then on it
measures the machine (processor, memory, disk, network, number of processes; 10 values, 5 times a second), sends a
heartbeat every 30 seconds and writes every sample to `$EDGEAI_HOME/agent/samples.csv`.

Expected in its output: `Enrolled as device ...`, `Reading real system metrics (10 features at 5 Hz)`,
`MQTT connected to localhost:9883`.

### 9. Check what the platform measured

```bash
scripts/local/check.sh
```

Expected: `"mode":"Real"`, `"database":{"connected":true,...}`, `"broker":{"enabled":true,"connected":true,...}`,
`"realOnline":1`, and one device line with `data System` and its processor, memory and disk figures. In the console
the indicator shows **REAL ENVIRONMENT**; the device page has a tab "Connection".

### 10. Train a model on the device's own data and roll it out

Let the agent record for at least 30 minutes of normal use, then:

```bash
IGNORE=disk_used_pct scripts/local/publish-model.sh "$EDGEAI_HOME/agent/samples.csv" workstation-health 1.0.0 "$DEVICE_CODE"
```

The script trains a model, uploads it, has the platform package, sign, verify and test it, releases it, and starts a
rollout that a second user approves. About 70 seconds later:

```bash
scripts/local/check.sh <rollout id printed by the script>
```

Expected: `Successful - All canary targets healthy within thresholds.`

Why `IGNORE=disk_used_pct`: the fill level of a disk only drifts in one direction. A model that saw it between 16.3 and
17.1 % for twenty minutes calls 18.4 % an anomaly, and the platform then rolls the version back for calling everything
abnormal. That is what happened in the first run of this guide (see the test report). Leave such a column out, or record
long enough to cover its whole normal range.

### 11. Check the automatic rollback

Roll out a version that cannot be right, for example one trained on other data, and watch it being taken back:

```bash
node scripts/local/make-wrong-samples.mjs "$EDGEAI_HOME/agent/samples.csv" "$EDGEAI_HOME/models/samples-wrong.csv"     # every value a tenth
IGNORE=disk_used_pct NOTES="Deliberately wrong version for the rollback check" scripts/local/publish-model.sh "$EDGEAI_HOME/models/samples-wrong.csv" workstation-health 1.0.1 "$DEVICE_CODE"
sleep 70; scripts/local/check.sh
```

Expected under `== rollbacks`: `1.0.1 -> 1.0.0  Auto: Anomaly rate 100 % exceeds limit 50 %.  <n> ms, limit 120 s, within limit: true`,
and the device line shows `model workstation-health 1.0.0` again. In the console: Deployments, Rollback History.

## Stop and remove

Stop the three programs with Ctrl+C. The agent keeps what it could not send in `$EDGEAI_HOME/agent/data` and sends it
after the next start.

To remove the installation: delete `$EDGEAI_HOME`, then as PostgreSQL administrator
`DROP DATABASE edgeai_dev; DROP ROLE edgeai_app;` (your names). This deletes all data of this installation.

## Problems

| What you see | Cause and remedy |
|--------------|------------------|
| `psql: command not found` | Set `PSQL` to the full path of `psql` |
| `password authentication failed for user "postgres"` | Give the administrator's password: `export PGPASSWORD=...` in your shell, for this session only |
| Console shows **DATABASE DISCONNECTED**, API answers 503 with `code: database_unavailable` | PostgreSQL is not reachable. Nothing is shown in its place. Start PostgreSQL; the platform reconnects by itself |
| `No <folder>/ca/ca.crt yet` from the broker | Start the platform once first |
| The agent cannot reach the broker | The broker is not running or uses another port. The agent meanwhile reports over HTTPS and collects its commands there, and tries the broker again |
| The agent refuses the platform's certificate | `EDGEAI_HOST` is not a name in the certificate of step 2. Delete `$EDGEAI_HOME/tls` and run `setup.sh` again with the right `EDGEAI_HOST` |
| A rollout ends `RolledBack` with `Anomaly rate ... exceeds limit` although the model should be good | The machine is outside the range of the recording. Record longer, and see the note on `IGNORE` in step 10 |
| `Could not copy ... The file is locked` during `build.sh` | Stop platform, broker and agent first |
| Console tests fail with `Vitest failed to find the runner` on Windows | Start `npx ng test` from a path with an upper-case drive letter (`D:\...`, not `d:\...`) |
