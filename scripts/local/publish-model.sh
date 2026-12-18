#!/usr/bin/env bash
# Trains a model from the samples a device recorded and takes it through the platform:
# upload -> package -> sign -> verify -> test -> release -> group -> rollout (approved by a second person) -> start.
#   scripts/local/publish-model.sh <samples.csv> <model name> <version> <device code>
#   SET_THRESHOLD=1 ...   also writes the model's suggested anomaly threshold into the device configuration
#   IGNORE=disk_used_pct ...   columns of the samples the model must not use (comma-separated). Leave out what only drifts
#                         slowly in one direction, such as the fill level of the disk, unless the recording covers its whole range
#   NOTES="..." ...       release notes of the version
set -euo pipefail
. "$(dirname "$0")/env.sh"
CSV=$1; NAME=$2; VER=$3; DEVICE_CODE=$4
OUT=$H/models/$NAME-$VER
sign_in
DEVICE_ID=$(get "/api/devices?search=$DEVICE_CODE&pageSize=50" | FIND deviceCode "$DEVICE_CODE")
[ -n "$DEVICE_ID" ] || { echo "No device $DEVICE_CODE." >&2; exit 1; }
CLASS_ID=$(get "/api/devices/$DEVICE_ID" | J deviceClassId)

echo "== train"
dotnet "$H/bin/forge/EdgeAI.ModelForge.dll" train "$CSV" "$OUT" --name "$NAME" --version "$VER" ${IGNORE:+--ignore "$IGNORE"}
THRESHOLD=$(J suggestedThreshold < "$OUT/training-report.json")
INPUT_SPEC=$(J inputSpec < "$OUT/specs.json"); OUTPUT_SPEC=$(J outputSpec < "$OUT/specs.json")

echo "== model"
MODEL_ID=$(get "/api/models?search=$NAME&pageSize=50" | FIND name "$NAME")
if [ -z "$MODEL_ID" ]; then
  MODEL_ID=$(post /api/models "{\"name\":\"$NAME\",\"description\":\"Health of a real device, trained on metrics the edge agent recorded on $DEVICE_CODE.\",\"taskType\":\"anomaly-detection\"}" | J id)
fi
echo "model $MODEL_ID"

echo "== version"
VERSION_JSON=$(curl -sk -X POST "$API/api/models/$MODEL_ID/versions" "${auth[@]}" \
  -F "file=@$OUT/$NAME-$VER.onnx" -F "version=$VER" -F "format=ONNX" --form-string "inputSpec=$INPUT_SPEC" --form-string "outputSpec=$OUTPUT_SPEC" \
  -F "targetDeviceClassIds=$CLASS_ID" -F "baselineStats=<$OUT/baseline.json" \
  --form-string "releaseNotes=${NOTES:-Trained with edgeai-modelforge on $(($(wc -l < "$CSV") - 1)) samples; suggested anomaly threshold $THRESHOLD.}")
VERSION_ID=$(echo "$VERSION_JSON" | J id)
[ -n "$VERSION_ID" ] || { echo "upload failed: $VERSION_JSON" >&2; exit 1; }
echo "version $VERSION_ID"

echo "== package, sign, verify"
echo "package: $(post "/api/models/$MODEL_ID/versions/$VERSION_ID/package" | J status)"
echo "signature: $(post "/api/models/$MODEL_ID/sign" "{\"versionId\":\"$VERSION_ID\"}" | J status)"
echo "verified: $(post "/api/models/$MODEL_ID/verify" "{\"versionId\":\"$VERSION_ID\"}" | J isValid)"
echo "== test"
TEST=$(post "/api/models/$MODEL_ID/versions/$VERSION_ID/evaluate?threshold=$THRESHOLD")
echo "passed: $(echo "$TEST" | J passed) $(echo "$TEST" | J metrics)"
echo "== release"
echo "status: $(post "/api/models/$MODEL_ID/versions/$VERSION_ID/release" | J status)"

echo "== group"
GROUP_ID=$(get "/api/device-groups?pageSize=100" | FIND name "Real devices")
if [ -z "$GROUP_ID" ]; then GROUP_ID=$(post /api/device-groups '{"name":"Real devices","description":"Machines running the agent on their own metrics"}' | J id); fi
post "/api/device-groups/$GROUP_ID/devices" "{\"deviceIds\":[\"$DEVICE_ID\"]}" > /dev/null
echo "group $GROUP_ID"

if [ "${SET_THRESHOLD:-0}" = 1 ]; then
  echo "== device configuration (anomaly threshold $THRESHOLD)"
  curl -sk -X PUT "$API/api/devices/$DEVICE_ID/configuration" "${auth[@]}" -H "Content-Type: application/json" \
    -d "{\"windowSeconds\":10,\"uploadIntervalSeconds\":15,\"heartbeatIntervalSeconds\":30,\"resourceSampleIntervalSeconds\":30,\"bufferMaxMb\":256,\"anomalyThreshold\":$THRESHOLD,\"sensorSource\":\"system\",\"sensorRateHz\":5}" | head -c 200; echo
fi

echo "== rollout"
CAMPAIGN=$(post /api/deployments "{\"name\":\"$NAME $VER to $DEVICE_CODE\",\"modelVersionId\":\"$VERSION_ID\",\"deviceGroupIds\":[\"$GROUP_ID\"],\"canaryPercent\":10,\"healthWindowSeconds\":60,\"minInferenceSamples\":50}")
CAMPAIGN_ID=$(echo "$CAMPAIGN" | J id)
[ -n "$CAMPAIGN_ID" ] || { echo "rollout failed: $CAMPAIGN" >&2; exit 1; }
if [ "$(echo "$CAMPAIGN" | J approvalRequired)" = "true" ]; then
  # Nobody approves their own rollout: a second user with the approver role does it. Its password is temporary and not kept.
  APPROVER_ID=$(get "/api/users?search=release-approver" | FIND username release-approver)
  if [ -z "$APPROVER_ID" ]; then
    APW=$(post /api/users '{"username":"release-approver","email":"release.approver@example.test","fullName":"Release Approver (local)","roles":["ReleaseApprover"]}' | J temporaryPassword)
  else
    APW=$(post "/api/users/$APPROVER_ID/reset-password" | J temporaryPassword)
  fi
  ATOKEN=$(curl -sk -X POST "$API/api/auth/login" -H "Content-Type: application/json" -d "{\"username\":\"release-approver\",\"password\":\"$APW\"}" | J accessToken)
  REQ_ID=$(post "/api/approvals/deployments/$CAMPAIGN_ID" '{"comment":"Rollout to a real device"}' | J id)
  echo "approval: $(curl -sk -X POST "$API/api/approvals/$REQ_ID/approve" -H "Authorization: Bearer $ATOKEN" -H "Content-Type: application/json" -d '{"comment":"Approved"}' | J status) (by release-approver)"
fi
echo "rollout $CAMPAIGN_ID: $(post "/api/deployments/$CAMPAIGN_ID/start" | J status)"
echo "Result in about 70 seconds: scripts/local/check.sh $CAMPAIGN_ID"
