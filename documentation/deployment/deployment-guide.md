# Deployment guide

Four ways to install, with the same program. Choose one.

| Way | Use it when | Section |
|-----|-------------|---------|
| Docker Compose on one Linux server | Normal case. Contains gateway, broker, backup and monitoring | A |
| One process and PostgreSQL | Docker is not allowed, or the server runs Windows | B |
| Helm on Kubernetes | A cluster exists | C |
| A deployment portal that publishes one port | The portal clones the repository and runs `docker compose` itself | D |

For a developer's machine, with your own PostgreSQL and the machine itself as a real device, see
[local installation with a real database and a real device](local-real-environment.md).

## What the server needs

| | Minimum | Recommended |
|---|---------|-------------|
| Processor | 2 cores, x64 or ARM64 | 4 cores |
| Memory | 4 GB | 8 GB |
| Disk | 20 GB | 100 GB |
| Open ports | 443 and 80 (browsers), 7443 (devices), 8883 (devices, MQTT) | same |

## A. Docker Compose

Needs Docker Engine with the Compose plugin (2.20 or newer), `openssl`, `git`, and internet access for the first build.
On Windows: Docker Desktop, and Git Bash for the commands below (see [Docker Desktop on Windows](#docker-desktop-on-windows)).

```bash
git clone <repository> /opt/edgeai && cd /opt/edgeai/infrastructure/docker     # main holds backend and frontend
./setup.sh edge.example.org          # name or IP address under which people and devices reach the server
docker compose up -d --build --wait
```

Open `https://edge.example.org/` and sign in as `admin`. The first password is in `secrets/Bootstrap__AdminPassword`. Change it
under "My account".

| Task | Command |
|------|---------|
| Ten simulated gateways | `docker compose --profile demo up -d --build` |
| The five-step demonstration | `docker compose run --rm fleet --report /var/lib/edgeai-fleet/report.md` (stop the simulated gateways first) |
| Prometheus and Grafana, reachable on the server only | `docker compose --profile monitoring up -d`, then `http://127.0.0.1:3000`, password in `secrets/grafana-password` |
| State and logs | `docker compose ps`, `docker compose logs -f api` |
| Update | Get the new version, then `./update.sh /opt/edgeai`. It makes a backup first |

**Certificate.** `setup.sh` creates its own certificate authority, so browsers show a warning until `secrets/platform-ca.crt` is
trusted on the PC. To use an official certificate, put `server.crt` (with the full chain) and `server.key` into `secrets/` before
running `setup.sh`.

**Keep a copy of `secrets/` in a safe place.** Without the key of the device authority every device must register again.

### Demo data

The first start fills the empty database with a copy of the demo platform, so a fresh clone shows real content at once: its
devices, device groups, trained and signed models with their versions, deployments with their rollbacks, readings, drift,
notifications, audit trail and users. It lives in `infrastructure/docker/demo-data/` (database dump of about 48 MB and the
model files) and is loaded by the one-shot service `demo-data` before the API starts. A database that already holds data is
never touched, so later starts and updates keep what you changed.

| | |
|---|---|
| Administrator | `admin` with the password of **this** installation (`secrets/Bootstrap__AdminPassword`); the snapshot holds no password for it |
| Other users of the snapshot | Keep their passwords from the demo platform. Sign in as `admin` and give them new ones under Users & Roles |
| Devices of the snapshot | Show as offline: they belong to the demo platform. New devices register as usual (Devices > Add device) |
| Simulated gateways of the snapshot (`demo-gw-001` to `demo-gw-010`) | Come online again with `docker compose --profile demo up -d`: the simulated fleet of this installation revokes their old certificates and enrols them under the same codes, so their history stays with them |
| Models of the snapshot | Keep their signatures: the packages verify with the public key that comes with the snapshot; new packages are signed with the key of this installation |
| Not in the snapshot | Private keys, secrets, sign-in sessions, open enrolment tokens |

`EDGEAI_DEMO_DATA=none` in `.env` starts an empty platform instead (reference data and the administrator only).
To start again from the snapshot, remove the data with `docker compose down -v` (everything in the database is lost), then
`docker compose up -d --wait`.

To renew the snapshot from a running platform (needs the PostgreSQL client tools):
`PGHOST=localhost PGPORT=5433 PGUSER=postgres demo-data/make-snapshot.sh <database> <folder with storage/ and keys/>`.
It removes sign-in sessions, open enrolment tokens and the administrator's password from the copy and takes only the public
signing keys.

### Docker Desktop on Windows

- Docker Desktop needs WSL 2 (`wsl --install --no-distribution` as administrator, then restart) and, without administrator
  rights, membership in the local group `docker-users`.
- Run `setup.sh` and `docker compose` in Git Bash. Give `setup.sh` the IP address of the PC (`ipconfig`), not `localhost`:
  devices and the simulated gateways use this address; the console also answers on `https://localhost/`.
- Ports 80, 443, 7443 and 8883 must be free on the PC. Another program on them stops the start with "port is already allocated".
- With OpenSSL 1.1.1 (older Git for Windows, see `openssl version`) an earlier `setup.sh` wrote the Basic Constraints twice into
  both certificate authorities. Devices and the API reject such an authority: no device can connect, and
  `openssl verify -CAfile secrets/platform-ca.crt secrets/server.crt` fails. Run `./setup.sh <address>` again: it issues the two
  authorities again with their own keys (everything they signed stays valid), then `docker compose restart api`.
- The first start downloads and builds about 2.5 GB of images; on a 4-core PC it took about 20 minutes. Later starts take
  less than a minute.

### Backup and restore

The service `backup` writes the database and the files every day to `infrastructure/docker/backups` and deletes copies older than
14 days (`EDGEAI_BACKUP_DAYS` in `.env`). Copy this folder to another machine.

```bash
docker compose run --rm backup once                     # one backup now
./restore.sh backups/edgeai-20261219T020000Z.dump       # replaces all current data; asks first
```

## B. One process and PostgreSQL

The API can serve the console and accept devices without gateway and broker. Devices then collect their commands over HTTPS.
This is the way used for the rehearsals on Windows.

1. Install the ASP.NET Core 10 runtime and PostgreSQL 17 or 18. Create a user and an empty database.
2. On a build machine:
   ```
   dotnet publish src/EdgeAI.API -c Release -o publish/api
   cd frontend/edge-ai-dashboard && npm ci && npx ng build        # result: dist/edge-ai-dashboard/browser
   ```
3. Copy both folders to the server and start `dotnet EdgeAI.API.dll` as a service (systemd, or `sc.exe create` on Windows) with
   these settings. Secrets can also be files in a folder named by `SecretsDirectory`, one file per setting.

| Setting | Value |
|---------|-------|
| `ConnectionStrings__EdgeAi` or `ConnectionStrings__DefaultConnection` | `Host=localhost;Database=edgeai;Username=...;Password=...` |
| `Jwt__SigningKey` | At least 64 random characters |
| `Bootstrap__AdminPassword` | First password of `admin` |
| `Database__MigrateOnStartup`, `Database__SeedOnStartup` | `true` |
| `Console__Root` | Folder with the built console |
| `Kestrel__Endpoints__Console__Url` | `https://*:443` |
| `Kestrel__Endpoints__Devices__Url` | `https://*:7443` |
| `Assistant__ApiKey` | Optional. API key of the AI assistant (module 30): an Anthropic key (`sk-ant-...`) uses the Claude API, an OpenAI key (`sk-proj-...` or `sk-...`) the OpenAI API; `Assistant__Provider` (`auto`, `anthropic`, `openai`) overrides the choice. Without a key the assistant's buttons stay hidden. The server must reach `api.anthropic.com` or `api.openai.com` on port 443. `Assistant__Model` (default `claude-opus-5-5`, or `gpt-4.1-mini` for OpenAI), `Assistant__Effort` (`low`, `medium`, `high`, Claude only) and `Assistant__InputPricePerMillion` / `Assistant__OutputPricePerMillion` (USD, for the cost shown next to each answer) tune it |
| `Kestrel__Endpoints__Devices__ClientCertificateMode` | `AllowCertificate` |
| `Kestrel__Certificates__Default__Path`, `__KeyPath` | Server certificate and key, PEM |
| `Agent__ApiBaseUrl` | `https://<server>:7443` |
| `Storage__FileSystem__Root`, `Signing__Local__KeyDirectory`, `Ca__Local__KeyDirectory` | Three folders that belong to the backup |

## C. Kubernetes

Build and push the two images, then use the secrets made by `setup.sh`:

```bash
kubectl create namespace edgeai
kubectl -n edgeai create secret generic edgeai-secrets --from-file=infrastructure/docker/secrets/
kubectl -n edgeai create secret tls edgeai-tls --cert=infrastructure/docker/secrets/server.crt --key=infrastructure/docker/secrets/server.key
helm install edgeai infrastructure/helm/edgeai -n edgeai --wait \
  --set host=edge.example.org,images.api=<registry>/api:<tag>,images.console=<registry>/console:<tag>
```

One installation per namespace. `values.yaml` explains every setting. `database.enabled=false` uses an existing PostgreSQL server.
Backups are the task of the cluster: include the volumes `platform` and `data-database-0`.

## D. Deployment portal, one published port

For a portal that clones the repository, runs one Compose command and publishes a single port that it chooses itself
(for example the SARJAN deployment portal). Nobody runs `setup.sh` there, so `docker-compose.prod.yml` prepares itself.

```bash
PORT=8080 docker compose --env-file .env.prod -f docker-compose.prod.yml --profile prod up -d --build
curl -i http://localhost:8080/          # any HTTP answer: the check of the portal passes
```

| What the portal expects | Where it is met |
|-------------------------|-----------------|
| `docker-compose.prod.yml` and the folders `backend/`, `frontend/`, `database/` in the root | `backend/` holds the Dockerfile of the API; its sources are in `src/` |
| Exactly one service publishes `${PORT}`, no fixed host port | `frontend`: `"${PORT}:8080"`. Database, backend and gateways talk inside the project network |
| Profile `prod` | Every service is in it |
| The application listens on 0.0.0.0 | nginx in `frontend` and Kestrel in `backend` listen on all addresses |
| Settings in `.env.prod`, no secret in the repository | `.env.prod` holds settings only. The service `secrets` creates passwords, keys and certificates on the first start (`backend/first-start.sh`) |
| Every Dockerfile: a non-root `USER` and a `HEALTHCHECK` | All six Dockerfiles of the repository |
| `/` answers within a minute | `frontend` starts at once and does not wait for the database or the backend |

**Services.** `secrets` (one-shot), `database` (PostgreSQL 18), `demo-data` (one-shot: loads the demo snapshot into an empty
database), `backend` (API), `frontend` (console, and the only public entry: it passes `/api`, `/openapi`, `/swagger` and
`/health` on to the backend), `fleet` (ten simulated gateways).

**How long it takes** (measured on 4 cores, 8 GB): the first build about 11 minutes, 9 of them the native build of the agent for
the simulated gateways. After the start `/` answers within 5 seconds, the backend is ready after about 40 seconds (it loads the
demo snapshot first), and the ten gateways are online after about 2 minutes.

**Sign-in.** User `admin`. Its first password is `EDGEAI_ADMIN_PASSWORD` in `.env.prod`. If that is empty, a random password is
created on the first start and shown once: `docker compose -f docker-compose.prod.yml --profile prod logs secrets`.
The password is set on the first start only; later change it under "My account".

**What is different from section A.** One plain HTTP port instead of HTTPS on 443, so the address of the portal decides whether
the browser uses HTTPS. No MQTT broker: devices fetch their commands over HTTPS. The device port 7443 is not published: the simulated gateways run
next to the platform and reach it inside the project network, and a real device comes in through the published address
(next paragraph but one). No backup service and no monitoring profile. For a server of your own use section A.

**What the Devices page shows there.** The ten simulated gateways come online within a minute. Those the demo snapshot knows
(`demo-gw-002` to `demo-gw-010`) start with an empty disk, say so to the platform, and get back the model version of their
last rollout: their model readings start about two minutes after the start. `demo-gw-001` is new to the snapshot and runs no
model until a rollout sends it one. The real PCs of the snapshot (`WS-01`, `DEV-...`) stay offline: they report to the
platform they were registered on.

**A real device.** A PC or gateway outside the server connects through the one published address, from agent 0.3.3 on.
The proxy of a portal ends the TLS connection, so the client certificate of a device cannot arrive. The agent therefore
signs every request with the private key of its device certificate (method, path, time and the hash of the body), and
`DeviceAuth__SignedRequests` in `docker-compose.prod.yml` lets the platform accept that in place of the TLS handshake.
The certificate is then checked as always: issued by the device authority, valid, registered, not revoked.
To add the device: in the console of the deployment open Devices > Add device, leave the platform address as proposed
(the address in the browser), download the start file, put it into the extracted agent package and run it. The package
is not part of a portal deployment; build it with
`dotnet publish src/EdgeAI.EdgeAgent -c Release -r win-x64 --self-contained true -p:PublishAot=false` (the output is the
folder `bin` of the package). The platform still announces `https://backend:7443` to a new device; the agent notices
that it cannot reach that name and keeps the address it registered at. Limits: a signed request is accepted for five
minutes before and after its time, so the clock of the device must be right, and a request someone captured could be
repeated within that time. Tested on 19 Dec 2026 on one machine, with the Windows package 0.3.3 against this Compose file on
port 8080: registration, the address kept, device Online, and a rollout of `pc-health 1.0.0` to it (package fetched, verified,
installed, health check passed, rollout Successful), with the ten simulated gateways online next to it. Not tested: the same
through the proxy of a real portal.

**AI assistant.** The chat and the assistant's cards appear only when the backend has an API key, and no key belongs in
the repository the portal builds from. To switch the assistant on, open a shell in the container of the backend (on the
portal: Your Containers, the backend container, Shell) and run:

```bash
mkdir -p /var/lib/edgeai/settings
bash -c 'read -rs KEY && printf %s "$KEY" > /var/lib/edgeai/settings/Assistant__ApiKey'   # paste the key, press Enter: it is not shown
chmod 600 /var/lib/edgeai/settings/Assistant__ApiKey
kill 1                                                                                    # the backend stops; Docker starts it again, now with the key
```

The console shows the chat after the backend is healthy again (about one minute) and the page is loaded again. The key stays in
the volume `platform`: a new deployment that keeps the volumes keeps it, one that removes them needs these steps again. Only
settings of the assistant (`Assistant__...`) are read from this folder, so a file there cannot change the signing key, the
database address or anything else. The server must reach `api.anthropic.com` or `api.openai.com` on port 443.

**From the pipeline.** The Jenkins job runs the same command in its stage Deploy, with the version that passed all tests, on
the server Jenkins runs on: [infrastructure/jenkins/README.md](../../infrastructure/jenkins/README.md), section "Deployment (CD)".

## Check after the installation

| Check | Expected |
|-------|----------|
| `https://<server>/health/ready` | `Healthy` |
| `https://<server>/api/devices` without sign-in | 401 |
| `https://<server>:7443/api/agent/commands` without certificate | 401 |
| Console, "Background jobs" | Every job healthy |
| Upload, test and release a model; roll it out to one device | Rollout successful |

## A real device

Build the agent for the device with `infrastructure/docker/edge-agent.Dockerfile` (`--build-arg RID=linux-arm64` or `linux-x64`,
on a machine with that processor). Copy `/opt/edgeai` from the image to the device and set:

| Setting | Value |
|---------|-------|
| `EDGEAGENT_Agent__ApiBaseUrl` | `https://<server>:7443` |
| `EDGEAGENT_Agent__DeviceCode` | Unique name of the device |
| File `/etc/edgeai/enrollment.token` | Token from the console, page "Enrolment" |
| `EDGEAGENT_Agent__SensorSource` | `system` on a real device: the agent reads the machine's own CPU, memory, disk, network and process metrics (10 features) instead of the platform's sensor-source setting. `mqtt` for industrial sensors on a broker |
| `EDGEAGENT_Agent__SampleLogFile` | Optional CSV file every sensor sample is appended to, the training data for `edgeai-modelforge train` |

A settings file with every option and a systemd unit are in `infrastructure/edge-agent/` (`agent.env.example`,
`edgeai-agent.service`). Without `EDGEAGENT_Agent__SensorSource` the agent uses what the platform configured for the
device, and that is `system` unless someone changed it. The agent never falls back to generated data: a source that
cannot be opened is reported as an error and produces nothing.

### A Windows laptop or workstation as a real device

Publish the agent once on the build machine (`dotnet publish src/EdgeAI.EdgeAgent -c Release -r win-x64 --self-contained -p:PublishAot=false -o laptop-agent/bin`),
put a `run.cmd` next to it that sets the variables above (`EDGEAGENT_Agent__SensorSource=system`, the token file, the platform's TLS
certificate as `EDGEAGENT_Agent__CaCertificateFile`), copy the folder to the laptop and start `run.cmd`. The platform's certificate must name
the address the laptop uses (`EDGEAI_HOST`, or the IP address in its subject alternative names) and port 7443 must be open in the
server's firewall (`netsh advfirewall firewall add rule name="EdgeAI platform" dir=in action=allow protocol=TCP localport=7443,8443`, as administrator).

The simpler way is the console: Devices > Add device gives the package and a `start-agent.cmd` for the device. Run once, it adds itself
to the user's Startup folder and runs the agent in the background under a supervisor that restarts it after a crash; from agent 0.2.0 the
agent also sends the device's error log and repairs what it can. See [agent-background-and-self-healing.md](agent-background-and-self-healing.md).

### A model trained on the device's own data

`dotnet EdgeAI.ModelForge.dll train <samples.csv> <out-dir> --name laptop-health --version 1.0.0` fits a linear auto-encoder (PCA, standardised
inputs) to the recorded samples and writes the ONNX file, `baseline.json` (the drift reference of the same samples), `specs.json` (input and
output specification for the upload) and `training-report.json` (components, explained variance, score percentiles and a suggested anomaly
threshold for the device configuration). Upload the file in the console, test, release and roll it out like any other version.

## Problems

| Sign | Cause and solution |
|------|--------------------|
| `run setup.sh first` | `.env` is missing. Run `setup.sh` |
| API restarts again and again | `docker compose logs api`. Usually the password in `secrets/` does not match an older database volume |
| Device does not connect | Is port 7443 open? Does `EDGEAI_HOST` in `.env` match the name in the certificate? |
| Device stays offline, but sends data | Port 8883 is closed. Commands still arrive over HTTPS, but later |
| Sign-in answers 429 | Too many attempts. Wait one minute |
