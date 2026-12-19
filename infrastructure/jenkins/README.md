# Jenkins: CI and CD without paid minutes

The pipeline of this repository runs on Jenkins, on any machine with Docker: a PC, a server, the deployment server
itself. It replaces the GitHub Actions workflow, which needs paid minutes for a private repository.

| File | What it is |
|------|------------|
| `Jenkinsfile` (repository root) | The pipeline: its stages and parameters |
| `stages/` | One script per stage; the Jenkinsfile only calls them |
| `Dockerfile`, `plugins.txt` | Jenkins with the Docker client and the plugins of a pipeline job |
| `casc.yaml` | Configuration as code: the user `admin` and the job `edgeai` |
| `compose.yml` | Jenkins and a Docker engine of its own for the pipeline |
| `compose.server.yml` | Addition for the deployment server: the stage Deploy uses the engine of the server |
| `setup.sh` | Creates the password of `admin` in `secrets/` (not in git) |

## Start

```bash
cd infrastructure/jenkins
./setup.sh
docker compose up -d --build
```

Open `http://localhost:8090/` and sign in as `admin` with the password in `secrets/jenkins-admin-password`.
The job `edgeai` is already there. **Build with Parameters** starts it; after its first run it looks for new commits
every five minutes by itself.

Jenkins listens on this machine only. To reach it from other machines put `JENKINS_BIND=0.0.0.0` into `.env` and
restart; set `JENKINS_PUBLIC_URL` to the address people use.

## Stages

| Stage | What it does | Runs in |
|-------|--------------|---------|
| Sources | Adds the console from its branch when the built branch has no `frontend` folder | Jenkins |
| Backend | Build, all .NET tests against PostgreSQL 18, known vulnerabilities in packages | `dotnet/sdk:10.0` |
| Agent | Native build of the edge agent for this processor, start without .NET installed | Docker build |
| AI services | Trains the anomaly model, exports ONNX and TFLite, tests the inference service | `python:3.13` |
| Console | Unit tests, production build, `npm audit` of what reaches the browser | `node:24` |
| Platform | Installation as documented, entry checks, five-step demonstration with ten native agents, broker sessions, backup, monitoring, restore, image and secret scan (Trivy), second start from the demo snapshot | Docker Compose |
| Deploy | Only with the parameter `DEPLOY`: starts the tested version with `docker-compose.prod.yml` | Docker Compose |

Parameters: `PLATFORM` (default on; off gives a run of the tests only), `DEPLOY` (default off), `DEPLOY_PORT`
(default 8080), `CONSOLE_BRANCH` (default `devlopment-frontend`).

Not in this pipeline: the second processor type (ARM64) and the installation on Kubernetes. They need machines of
their own and stay in `.github/workflows/ci.yml`.

## Why Jenkins has a Docker engine of its own

Everything the pipeline builds and starts lives in the service `docker` of `compose.yml`, not on the machine itself.
The test installation publishes 80, 443, 7443 and 8883 there, so it never meets a platform that already runs on the
machine, and a failed run leaves nothing behind on it. The pipeline reaches its test installation under the name
`edgeai.test`. The first run downloads the build images and takes longer; later runs reuse them (volume `engine`).

## Which repository and branch

Defaults: the public repository `rahul23-26/Device_Monitoring`, branch `developement-backend`. Other values go into
`.env` next to `compose.yml`, followed by `docker compose up -d`:

```bash
EDGEAI_REPO_URL=https://github.com/<owner>/<repository>.git
EDGEAI_REPO_BRANCH=main
```

A private repository also needs read access: put a token that may read it into `secrets/repository-token` and add

```bash
EDGEAI_REPO_USER=<GitHub user of the token>
EDGEAI_REPO_CREDENTIALS=repository
```

The token stays in `secrets/`, which git ignores. It never belongs in `.env`, the Jenkinsfile or a commit.

## Deployment (CD)

**Rehearsal, anywhere.** Run the job with `DEPLOY` ticked. The platform starts inside the engine of the pipeline, the
stage waits until `/health/ready` answers 200, and then removes the platform again: nothing is published on the machine,
so nobody could reach it, and it would take the memory of the next run.

**On the deployment server, full installation (`DEPLOY_TARGET=server`, the default).** For a server that real devices
connect to: devices on 7443, MQTT on 8883, agent packages on the Add Device page. Prepare the installation once, then
every run with `DEPLOY` updates it:

```bash
# once, on the server (the folder may be an installation that exists already, such as ~/edgeai)
git clone https://github.com/rahul23-26/Device_Monitoring.git /opt/edgeai && cd /opt/edgeai/infrastructure/docker
./setup.sh <public address of the server>          # passwords, keys, certificates, .env; kept on later runs
docker compose up -d --wait && ./agent-packages.sh # first start, and the agent packages for Add Device
sudo chown -R 1000:1000 /opt/edgeai                # 1000: the user of Jenkins in its container

# Jenkins on the same server, with its Docker engine
cd /opt/edgeai/infrastructure/jenkins && ./setup.sh
printf 'EDGEAI_DEPLOY_DIR=/opt/edgeai\nDOCKER_GID=%s\n' "$(stat -c %g /var/run/docker.sock)" >> .env
docker compose -f compose.yml -f compose.server.yml up -d --build
```

A run with `DEPLOY` (target `server`) then calls `infrastructure/docker/update.sh` for `EDGEAI_DEPLOY_DIR`: a backup of
the database, the tested sources copied in (secrets, `.env`, backups and the agent packages stay), new images, a start
that waits for every health check, and the agent packages of this version (`agent-packages.sh`: Windows x64, Linux x64,
Linux ARM64, with the certificate authority and the address of this server). Open the firewall of the server for 443
(console) and 7443 (devices), and 8883 for MQTT.

**On the deployment server, portal (`DEPLOY_TARGET=portal`).** Jenkins then starts the platform with the Docker engine of the server itself:

```bash
sudo mkdir -p /opt/edgeai && sudo chown 1000:1000 /opt/edgeai   # 1000: the user of Jenkins in its container
printf 'EDGEAI_DEPLOY_DIR=/opt/edgeai\nDOCKER_GID=%s\n' "$(stat -c %g /var/run/docker.sock)" >> .env
docker compose -f compose.yml -f compose.server.yml up -d --build
```

Each run with `DEPLOY` copies the tested sources to `/opt/edgeai` and runs
`docker compose -p edgeai-prod -f docker-compose.prod.yml --profile prod up -d --build` there. The data of the platform is
in volumes and stays; only the containers are renewed. The console is then on `http://<server>:<DEPLOY_PORT>/`.

To deploy every commit that passes, change the default of `DEPLOY` in the Jenkinsfile to `true`.

## Stop, update, remove

```bash
docker compose stop                 # stop; start again with: docker compose start
docker compose up -d --build        # after a change of this folder
docker compose down -v              # remove Jenkins, its history and the images the pipeline built
```
