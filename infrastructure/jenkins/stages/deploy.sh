#!/usr/bin/env bash
# Stage "Deploy", DEPLOY_TARGET=server: updates the full installation in EDGEAI_DEPLOY_DIR (prepared once with
# infrastructure/docker/setup.sh <address of the server>) with infrastructure/docker/update.sh: backup of the database,
# new images, start, then the agent packages for the "Add Device" page. Devices connect on 7443, as before.
#
# Stage "Deploy", DEPLOY_TARGET=portal: starts the version that passed all tests with docker-compose.prod.yml (one published port), the way a
# deployment portal does it. Data of an earlier deployment stays: the volumes are kept, only the containers are renewed.
#   DEPLOY_PORT                  the published port (default 8080)
#   EDGEAI_DEPLOY_DIR            folder the sources are copied to; it must have the same path for Jenkins and for the engine
#   EDGEAI_DEPLOY_DOCKER_HOST    Docker engine that runs the platform. Empty: the engine next to Jenkins (a rehearsal);
#                                on the deployment server compose.server.yml sets the engine of the server itself.
#   EDGEAI_DEPLOY_PROJECT        Compose project of the deployment (default edgeai-prod). Not "edgeai": under that name the
#                                stage Platform installs and removes its test platform, in a rehearsal in the same engine.
# A rehearsal removes the platform again once it has answered: nobody can reach it inside the engine of the pipeline, and
# it would take the memory of the next run. On the deployment server the platform stays.
set -euo pipefail
dir="${EDGEAI_DEPLOY_DIR:-$JENKINS_HOME/deploy/edgeai}"
port="${DEPLOY_PORT:-8080}"
project="${EDGEAI_DEPLOY_PROJECT:-edgeai-prod}"
compose() { docker compose -p "$project" -f docker-compose.prod.yml --profile prod "$@"; }
if [ -n "${EDGEAI_DEPLOY_DOCKER_HOST:-}" ]; then
  export DOCKER_HOST="$EDGEAI_DEPLOY_DOCKER_HOST"; unset DOCKER_TLS_VERIFY DOCKER_CERT_PATH
  address="http://${EDGEAI_DEPLOY_ADDRESS:-host.docker.internal}:$port/"
else
  address="http://docker:$port/"
  trap 'compose down -v > /dev/null 2>&1 && echo "Rehearsal: the platform is removed again. On the deployment server it stays."' EXIT
fi
if [ "${DEPLOY_TARGET:-portal}" = server ]; then
  [ -s "$dir/infrastructure/docker/.env" ] || { echo "No installation in $dir: run infrastructure/docker/setup.sh <address of the server> there once (see infrastructure/jenkins/README.md)" >&2; exit 1; }
  bash infrastructure/docker/update.sh "$dir"
  cd "$dir/infrastructure/docker"
  docker compose ps
  host="$(sed -n 's/^EDGEAI_HOST=//p' .env | tail -1)"
  [ -s downloads/agents.json ] && { echo "Agent packages:"; cat downloads/agents.json; } || echo "Warning: no agent packages in $dir/infrastructure/docker/downloads" >&2
  echo "Deployed: console https://$host/   devices https://$host:7443"
  exit 0
fi
mkdir -p "$dir"
# The sources of this build, without what belongs to the pipeline itself.
tar --exclude=.git --exclude=artifacts --exclude=node_modules --exclude='*/bin' --exclude='*/obj' \
    --exclude=infrastructure/docker/secrets --exclude=infrastructure/docker/backups --exclude=infrastructure/jenkins/secrets -cf - . | tar -xf - -C "$dir"
cd "$dir"
cp .env.prod .env
export PORT="$port"
compose up -d --build
echo "Waiting for $address"
for i in $(seq 60); do
  code=$(curl -s -o /dev/null -w '%{http_code}' "$address" || true)
  [ "$code" != 000 ] && { echo "Deployed: $address answers with $code"; break; }
  sleep 5
done
[ "$code" != 000 ] || { compose ps -a; exit 1; }
for i in $(seq 60); do
  ready=$(curl -s -o /dev/null -w '%{http_code}' "${address}health/ready" || true)
  [ "$ready" = 200 ] && { echo "Platform ready: ${address}health/ready answers with 200"; exit 0; }
  sleep 5
done
echo "The console answers, but ${address}health/ready gave $ready after 5 minutes"; compose ps -a; exit 1
