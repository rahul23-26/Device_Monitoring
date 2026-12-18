#!/usr/bin/env bash
# Starts the API (and the console, when it is built) of a local installation. Runs until stopped with Ctrl+C.
# The environment is "Local", not "Development": a developer's user secrets, which may name another database, are not read.
#   scripts/local/start-platform.sh
#   MQTT=off scripts/local/start-platform.sh      without a broker: devices then use HTTPS only
set -euo pipefail
. "$(dirname "$0")/env.sh"
set -a; . "$H/run.env"; set +a
export ASPNETCORE_ENVIRONMENT=Local
export ASPNETCORE_URLS=https://$API_BIND:$API_PORT
export Kestrel__Certificates__Default__Path=$H/tls/server.pem
export Kestrel__Certificates__Default__KeyPath=$H/tls/server.key.pem
export ConnectionStrings__DefaultConnection="Host=$PGHOST;Port=$PGPORT;Database=$APP_DB;Username=$APP_ROLE;Password=$DB_PASSWORD"
# true: the API brings the schema up to date itself. false: you ran the scripts of database/ (see database/README.md).
export Database__MigrateOnStartup=${MIGRATE:-true}
export Database__SeedOnStartup=true
export Jwt__SigningKey=$JWT_KEY
export Bootstrap__AdminPassword=$ADMIN_PASSWORD
export Storage__FileSystem__Root=$H/storage
export Signing__Local__KeyDirectory=$H/keys
export Ca__Local__KeyDirectory=$H/ca
export SecretsDirectory=$H/no-secret-files
# What a device is told at registration.
export Agent__ApiBaseUrl=https://$EDGEAI_HOST:$API_PORT
export Agent__MqttHost=$EDGEAI_HOST
export Agent__MqttPort=$MQTT_DEVICE_PORT
export Agent__MqttTls=true
if [ "${MQTT:-on}" = on ]; then
  export Mqtt__Enabled=true Mqtt__Host=127.0.0.1 Mqtt__Port=$MQTT_PLATFORM_PORT Mqtt__Tls=false Mqtt__Username=edgeai-api
  Mqtt__Password=$(cat "$H/broker.password"); export Mqtt__Password
fi
export Workers__Enabled=true
console=${CONSOLE_ROOT:-$REPO/frontend/edge-ai-dashboard/dist/edge-ai-dashboard/browser}
if [ -f "$console/index.html" ]; then export Console__Root=$console; fi
cd "$H/bin/api"
exec dotnet EdgeAI.API.dll
