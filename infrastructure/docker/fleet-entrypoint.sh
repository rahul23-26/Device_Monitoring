#!/usr/bin/env bash
# Registers and runs the simulated gateways. Extra arguments go to the demo runner:
#   docker compose run --rm fleet --report /var/lib/edgeai-fleet/report.md      runs the five-step demonstration
set -euo pipefail
EDGEAI_DEMO_PASSWORD="$(cat /run/secrets/Bootstrap__AdminPassword)"
export EDGEAI_DEMO_PASSWORD
exec dotnet /opt/edgeai/demo/EdgeAI.DemoRunner.dll --api "$EDGEAI_API" --mqtt "${EDGEAI_MQTT:-}" --ca /run/secrets/platform-ca.crt \
  --agent /opt/edgeai/agent/edgeai-agent.dll --models /opt/edgeai/models --data /var/lib/edgeai-fleet --devices "${EDGEAI_DEVICES:-10}" "$@"
