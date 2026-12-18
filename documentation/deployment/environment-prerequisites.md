# Environment Prerequisites (Developer Workstation)

Audit of the development PC performed 2026-12-17.

## Already installed

| Software | Found | Usable for |
|----------|-------|------------|
| .NET SDK | 9.0.318 | Not sufficient - spec requires .NET 10 LTS |
| Node.js / npm | 24.14.1 / 11.11.0 | Angular dashboard |
| Angular CLI | 21.2.3 | Angular dashboard |
| PostgreSQL | 17 | Local development database (migrations stay 17-compatible) |
| Git | 2.35.1 | |

## To install (priority order)

| # | Software | Version | Needed from | Purpose | Install command (winget) |
|---|----------|---------|-------------|---------|---------------------------|
| 1 | .NET 10 SDK | 10.0.x LTS | Phase 3 | Backend, workers, Native AOT edge agent | `winget install Microsoft.DotNet.SDK.10` |
| 2 | WSL 2 + Docker Desktop | latest | Phase 3 (DB containers), mandatory from Phase 5 | All infrastructure containers and the simulated agent fleet | `wsl --install` (reboot) then `winget install Docker.DockerDesktop` |
| 3 | Python 3.13 | 3.13.x | Phase 5 | model-inference runtime, anomaly-detection training/export, synthetic data generator | `winget install Python.Python.3.13` (add to PATH) |
| 4 | PostgreSQL 18 (optional locally) | 18.x | Phase 2 | Spec target; otherwise use the `postgres:18` container | `winget install PostgreSQL.PostgreSQL.18` |
| 5 | Cosign | latest | Phase 4 | Sigstore interoperability verification of package signatures | `winget install Sigstore.Cosign` |
| 6 | Vault CLI | latest | Phase 3 | Local dev secrets, PKI and Transit bootstrap | `winget install HashiCorp.Vault` |
| 7 | Helm, kubectl, kind | latest | Phase 11 | Kubernetes chart and local cluster validation | `winget install Helm.Helm Kubernetes.kubectl Kubernetes.kind` |
| 8 | k6 | latest | Phase 10 | Performance tests | `winget install k6.k6` |
| 9 | Trivy | latest | Phase 11 | Vulnerability and secret scanning | `winget install AquaSecurity.Trivy` |
| 10 | Mosquitto client tools (optional) | latest | Phase 5 | `mosquitto_sub`/`mosquitto_pub` for MQTT debugging | `winget install EclipseFoundation.Mosquitto` |

Runs only as containers (no native install): Mosquitto broker, MinIO, Kafka, Valkey, Vault server,
Keycloak, Kong, Prometheus, Grafana, SonarQube.

## Native AOT cross-compilation note

Native AOT for `linux-x64` and `linux-arm64` is produced inside the Linux build container
(`infrastructure/docker/edge-agent.Dockerfile`), not on Windows. Docker Desktop is therefore required
to build the agent binaries used in the demo.

## Private PostgreSQL cluster for tests (no admin rights, no shared credentials)

The installed PostgreSQL 17 binaries can run a throw-away cluster on another port, isolated from any existing
server. This is what the database and API tests use on the development PC:

```
"C:\Program Files\PostgreSQL\17\bin\initdb.exe" -D D:\tmp\edgeai-pg17 -U postgres -A trust -E UTF8 --no-locale
"C:\Program Files\PostgreSQL\17\bin\pg_ctl.exe" -D D:\tmp\edgeai-pg17 -o "-p 5433 -c listen_addresses=localhost" -l D:\tmp\edgeai-pg17\server.log start
set EDGEAI_TEST_DB=Host=localhost;Port=5433;Username=postgres;Database=postgres
dotnet test EdgeAI.slnx
```

Trust authentication is acceptable only because the cluster listens on localhost, holds no real data and is
dropped at will (`pg_ctl stop`, delete the folder). CI uses the `postgres:18` container instead.
