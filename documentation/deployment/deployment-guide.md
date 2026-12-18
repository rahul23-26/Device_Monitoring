# Deployment guide

Three ways to install, with the same program. Choose one.

| Way | Use it when | Section |
|-----|-------------|---------|
| Docker Compose on one Linux server | Normal case. Contains gateway, broker, backup and monitoring | A |
| One process and PostgreSQL | Docker is not allowed, or the server runs Windows | B |
| Helm on Kubernetes | A cluster exists | C |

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

Needs Docker Engine with the Compose plugin, `openssl`, `git`, and internet access for the first build.

```bash
git clone -b developement-backend <repository> /opt/edgeai && cd /opt/edgeai
git fetch origin devlopment-frontend && git checkout FETCH_HEAD -- frontend     # not needed once both are merged to main
cd infrastructure/docker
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
