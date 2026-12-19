#!/usr/bin/env bash
# Stage "Platform": the server installation as documented, with ten gateways and the five-step demonstration, backup,
# monitoring, restore, the scan of images and repository, and a second start from the demo snapshot.
# The steps of the job "platform" in .github/workflows/ci.yml, for the Docker engine next to Jenkins: the installation
# publishes its ports there, and the pipeline reaches it as edgeai.test.
set -euo pipefail
cd infrastructure/docker
say() { printf '\n== %s (%s)\n' "$1" "$(date +%T)"; }
check() { [ "$2" = "$3" ] && echo "$1: $2" || { echo "$1: expected $3, got $2"; exit 1; }; }
failed() { docker compose ps -a --format '{{.Service}} {{.State}} {{.Health}}'; docker compose logs --tail "${2:-8}" $1 | cut -c1-600; exit 1; }
count() { docker compose exec -T database psql -U edgeai -d edgeai -tAc "$1"; }

say "Install"
docker compose --profile demo --profile monitoring down -v > /dev/null 2>&1 || true # what an interrupted run left behind
./setup.sh edgeai.test
sed -i '/^EDGEAI_DEMO_DATA=/d' .env
echo "EDGEAI_DEMO_DATA=none" >> .env # the demonstration measures an empty platform; the demo snapshot has its own step below
docker compose --profile demo --profile monitoring build -q
docker compose up -d --wait --wait-timeout 300 || failed "api gateway broker" 5

say "Browser and device entry"
ca=(--cacert secrets/platform-ca.crt -sS)
check "http is redirected" "$(curl -sS -o /dev/null -w '%{http_code}' http://edgeai.test/)" 308
check "console" "$(curl "${ca[@]}" -o /dev/null -w '%{http_code}' https://edgeai.test/devices/1)" 200
check "api through the gateway" "$(curl "${ca[@]}" -o /dev/null -w '%{http_code}' https://edgeai.test/health/ready)" 200
check "api needs a sign-in" "$(curl "${ca[@]}" -o /dev/null -w '%{http_code}' https://edgeai.test/api/devices)" 401
check "agent api needs a certificate" "$(curl "${ca[@]}" -o /dev/null -w '%{http_code}' 'https://edgeai.test:7443/api/agent/commands?wait=0')" 401
check "metrics are not public" "$(curl "${ca[@]}" -o /dev/null -w '%{http_code}' https://edgeai.test:7443/metrics)" 401

say "Demonstration"
docker compose run --rm -T fleet --report /var/lib/edgeai-fleet/report.md || failed "api broker"

say "Devices used the broker"
connected=$(docker compose logs broker | grep -c "as device-demo-gw" || true)
echo "$connected broker sessions of devices"; [ "$connected" -ge 10 ]

say "Backup and monitoring"
docker compose run --rm backup once
docker compose --profile monitoring up -d prometheus grafana; sleep 40
query() { docker compose exec -T prometheus wget -qO- "http://127.0.0.1:9090/api/v1/query?query=$1"; }
query up | grep -o '"job":"[a-z]*"},"value":\[[0-9.]*,"[01]"'
[ "$(query 'sum(up)' | grep -o '"2"')" = '"2"' ]

say "Restore"
state() { count "select (select count(*) from devices) || ' devices, ' || (select count(*) from deployment_campaigns) || ' rollouts'"; }
before=$(state)
docker compose exec -T database psql -q -U edgeai -d edgeai -c "delete from deployment_targets; delete from rollback_history; delete from device_group_mapping"
engine=(DOCKER_HOST="${DOCKER_HOST:-}" DOCKER_CERT_PATH="${DOCKER_CERT_PATH:-}" DOCKER_TLS_VERIFY="${DOCKER_TLS_VERIFY:-}")
echo restore | sudo env "${engine[@]}" ./restore.sh "$(sudo ls -t backups/ | grep '\.dump$' | head -1 | sed 's|^|backups/|')"
docker compose up -d --wait --wait-timeout 120 api gateway
after=$(state); targets=$(count "select count(*) from deployment_targets")
echo "restored: $after, $targets rollout targets"; [ "$before" = "$after" ] && [ "$targets" -gt 0 ]

say "Scan images and repository"
for image in edgeai/api edgeai/console edgeai/fleet; do
  docker run --rm -v /var/run/docker.sock:/var/run/docker.sock -v trivy-cache:/root/.cache aquasec/trivy:latest image --quiet --severity CRITICAL --ignore-unfixed --exit-code 1 "$image" > scan.log 2>&1 \
    || { grep -oE "[a-z0-9.+-]+ +│ CVE-[0-9-]+" scan.log | sort -u | head -5 | sed "s|^|$image: |"; tail -5 scan.log; exit 1; }
  echo "$image: no critical vulnerability with a fix"
done
docker run --rm -v "$WORKSPACE:/repo:ro" -v trivy-cache:/root/.cache aquasec/trivy:latest fs --quiet --scanners secret \
  --skip-dirs infrastructure/docker/secrets --skip-dirs infrastructure/jenkins/secrets --skip-dirs artifacts --exit-code 1 /repo

say "Start again from the demo snapshot"
# What a fresh clone gets by default: the data of the demo platform. Its ten gateways hold certificates of that
# platform, so the simulated fleet of this installation enrols them again under their own codes.
docker compose --profile demo --profile monitoring down -v > /dev/null 2>&1
sed -i '/^EDGEAI_DEMO_DATA=/d' .env
docker compose up -d --wait --wait-timeout 300 || failed "demo-data api" 5
devices=$(count "select count(*) from devices"); versions=$(count "select count(*) from model_versions"); campaigns=$(count "select count(*) from deployment_campaigns")
echo "snapshot: $devices devices, $versions model versions, $campaigns rollouts"
[ "$devices" -ge 10 ] && [ "$versions" -gt 0 ] && [ "$campaigns" -gt 0 ]
docker compose run --rm -T fleet --only-fleet || failed api

say "Platform stage passed"
