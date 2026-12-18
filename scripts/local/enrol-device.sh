#!/usr/bin/env bash
# Creates a one-time enrolment token for one device and stores it where start-agent.sh expects it.
# The same can be done in the console: Devices, Add Device.
#   scripts/local/enrol-device.sh [device class code, default GATEWAY_X64]
set -euo pipefail
. "$(dirname "$0")/env.sh"
sign_in
class=${1:-GATEWAY_X64}
class_id=$(get "/api/device-classes" | FIND code "$class")
[ -n "$class_id" ] || { echo "Unknown device class $class." >&2; exit 1; }
umask 077
post /api/devices/enrollment-tokens "{\"deviceClassId\":\"$class_id\",\"description\":\"Local device\",\"ttlHours\":24}" | J token > "$H/agent/enrollment.token"
[ -s "$H/agent/enrollment.token" ] || { echo "The platform returned no token." >&2; exit 1; }
echo "token for one $class device written to $H/agent/enrollment.token (valid 24 hours, usable once)"
