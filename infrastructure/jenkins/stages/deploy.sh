#!/usr/bin/env bash
# Stage "Deploy": starts the version that passed all tests with docker-compose.prod.yml (one published port), the way a
# deployment portal does it. Data of an earlier deployment stays: the volumes are kept, only the containers are renewed.
#   DEPLOY_PORT                  the published port (default 8080)
#   EDGEAI_DEPLOY_DIR            folder the sources are copied to; it must have the same path for Jenkins and for the engine
#   EDGEAI_DEPLOY_DOCKER_HOST    Docker engine that runs the platform. Empty: the engine next to Jenkins (a rehearsal);
#                                on the deployment server compose.server.yml sets the engine of the server itself.
set -euo pipefail
dir="${EDGEAI_DEPLOY_DIR:-$JENKINS_HOME/deploy/edgeai}"
port="${DEPLOY_PORT:-8080}"
if [ -n "${EDGEAI_DEPLOY_DOCKER_HOST:-}" ]; then
  export DOCKER_HOST="$EDGEAI_DEPLOY_DOCKER_HOST"; unset DOCKER_TLS_VERIFY DOCKER_CERT_PATH
  address="http://${EDGEAI_DEPLOY_ADDRESS:-host.docker.internal}:$port/"
else
  address="http://docker:$port/"
fi
mkdir -p "$dir"
# The sources of this build, without what belongs to the pipeline itself.
tar --exclude=.git --exclude=artifacts --exclude=node_modules --exclude='*/bin' --exclude='*/obj' \
    --exclude=infrastructure/docker/secrets --exclude=infrastructure/docker/backups --exclude=infrastructure/jenkins/secrets -cf - . | tar -xf - -C "$dir"
cd "$dir"
cp .env.prod .env
export PORT="$port"
docker compose -f docker-compose.prod.yml --profile prod up -d --build
echo "Waiting for $address"
for i in $(seq 60); do
  code=$(curl -s -o /dev/null -w '%{http_code}' "$address" || true)
  [ "$code" != 000 ] && { echo "Deployed: $address answers with $code"; break; }
  sleep 5
done
[ "$code" != 000 ] || { docker compose -f docker-compose.prod.yml --profile prod ps -a; exit 1; }
for i in $(seq 60); do
  ready=$(curl -s -o /dev/null -w '%{http_code}' "${address}health/ready" || true)
  [ "$ready" = 200 ] && { echo "Platform ready: ${address}health/ready answers with 200"; exit 0; }
  sleep 5
done
echo "The console answers, but ${address}health/ready gave $ready after 5 minutes"; docker compose -f docker-compose.prod.yml --profile prod ps -a; exit 1
