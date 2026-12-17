# Phase 11 - Containers, server installation and CI/CD

## Objective

Install the complete platform on one server with three commands, and prove it automatically on both processor types.

## Files created / changed

| Path | Purpose |
|------|---------|
| `infrastructure/docker/*.Dockerfile` | API, native agent, demonstration fleet |
| `infrastructure/docker/compose.yml` | Gateway, console, API, broker, database, backup; optional fleet and monitoring |
| `infrastructure/docker/setup.sh`, `update.sh`, `backup.sh`, `restore.sh` | Operation |
| `infrastructure/docker/{kong,mosquitto,prometheus,grafana}` | Configuration |
| `infrastructure/helm/edgeai` | Kubernetes |
| `.github/workflows/ci.yml`, `.gitlab-ci.yml` | Pipelines |

## Implementation summary

- **Devices do not pass the gateway.** They connect straight to the API and the broker, because only the end of the TLS connection
  can check the client certificate.
- **Secrets are files.** A file name such as `Jwt__SigningKey` is read as a setting.
- **The native agent** needs no .NET on the device. CI builds it on a machine of each processor type.
- **CI installs the platform as the guide describes**, runs the demonstration, makes a backup, deletes data, restores it, and then
  installs the same images with Helm on a small cluster.

## Faults found by running it

| Fault | Fix |
|-------|-----|
| PostgreSQL 18 reports a refused deletion with another error code | Test accepts both codes; no program code depends on it |
| No release of the ONNX converter for Python 3.13 | The graph is written directly and compared with the trained model |
| A model saved with a Python function could not be loaded by the TFLite export | Standard layers only |
| Critical vulnerability in the old console base image | Current image, fixes installed during the build |

## Completed and pending

Completed: see the CI section of the [test execution report](../../testing/test-execution-report.md).
Pending: installation on the target server, Vault, cosign, run of the GitLab pipeline.
