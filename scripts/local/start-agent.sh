#!/usr/bin/env bash
# Starts the edge agent on this machine as a real device. Runs until stopped with Ctrl+C.
# It reads the machine's own processor, memory, disk and network figures (sensor source "system"); nothing is generated.
# At the first start it registers with the token of enrol-device.sh and receives its certificate; later starts reuse it.
#   DEVICE_CODE=my-pc-01 scripts/local/start-agent.sh
set -euo pipefail
. "$(dirname "$0")/env.sh"
export EDGEAGENT_Agent__ApiBaseUrl=https://$EDGEAI_HOST:$API_PORT
export EDGEAGENT_Agent__MqttHost=$EDGEAI_HOST
export EDGEAGENT_Agent__MqttPort=$MQTT_DEVICE_PORT
export EDGEAGENT_Agent__MqttTls=true
export EDGEAGENT_Agent__DeviceCode=${DEVICE_CODE:-local-device-01}
export EDGEAGENT_Agent__DeviceName=${DEVICE_NAME:-$(hostname)}
export EDGEAGENT_Agent__DeviceClassCode=${DEVICE_CLASS:-GATEWAY_X64}
export EDGEAGENT_Agent__EnrollmentTokenFile=$H/agent/enrollment.token
export EDGEAGENT_Agent__DataDirectory=$H/agent/data
# The platform's certificate from setup.sh: the agent trusts this one and no other.
export EDGEAGENT_Agent__CaCertificateFile=$H/tls/server.pem
# Every sensor sample, as training data for publish-model.sh.
export EDGEAGENT_Agent__SampleLogFile=$H/agent/samples.csv
cd "$H/agent"
exec dotnet "$H/bin/agent/edgeai-agent.dll"
