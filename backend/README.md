# Backend container

The backend is the platform API (`src/EdgeAI.API`) with its layers `EdgeAI.Application`, `EdgeAI.Domain`,
`EdgeAI.Infrastructure`, `EdgeAI.Integration` and `EdgeAI.Shared`. The sources stay in `src/`, because the API, the edge
agent and the tools are one .NET solution (`EdgeAI.slnx`) and share projects. This folder holds what turns them into the
backend container.

| File | Purpose |
|---|---|
| `Dockerfile` | Builds the API image. Build from the repository root: `docker build -f backend/Dockerfile -t edgeai/api .` It runs as a non-root user and has a health check on `/health/ready`. |
| `first-start.sh` | Used by `docker-compose.prod.yml` only: creates the database password, the token signing key, the first administrator password, the device certificate authority and the server certificate of an installation on its first start. Files that exist are kept. |

Both Compose files use this image:

- `docker-compose.yml` (with `infrastructure/docker/compose.yml`): the full installation on a server of your own.
- `docker-compose.prod.yml`: the deployment on a portal that publishes one port, see
  [deployment guide, section D](../documentation/deployment/deployment-guide.md#d-deployment-portal-one-published-port).
