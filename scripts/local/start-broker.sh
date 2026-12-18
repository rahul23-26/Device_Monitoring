#!/usr/bin/env bash
# Starts the development MQTT broker of a local installation. Runs until stopped with Ctrl+C.
# Devices: TLS, a certificate of the platform's device authority is required. Platform: this machine only, with a password.
# Start the platform once before: it creates the device authority ($EDGEAI_HOME/ca/ca.crt) on its first start.
# A server installation uses Mosquitto with the files in infrastructure/docker/mosquitto instead.
#   scripts/local/start-broker.sh
set -euo pipefail
. "$(dirname "$0")/env.sh"
[ -f "$H/ca/ca.crt" ] || { echo "No $H/ca/ca.crt yet. Start the platform once first." >&2; exit 1; }
exec dotnet "$H/bin/broker/edgeai-devbroker.dll" --ca "$H/ca/ca.crt" --cert "$H/tls/server.pem" --key "$H/tls/server.key.pem" \
  --platform-password-file "$H/broker.password" --device-port "$MQTT_DEVICE_PORT" --platform-port "$MQTT_PLATFORM_PORT" --bind "$MQTT_BIND"
