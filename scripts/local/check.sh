#!/usr/bin/env bash
# Shows what the platform measured: database, broker, devices and their data source, and rollbacks with their duration.
#   scripts/local/check.sh [rollout id]
set -euo pipefail
. "$(dirname "$0")/env.sh"
sign_in
echo "== environment (GET /api/system/environment)"
get /api/system/environment; echo
echo "== devices"
get "/api/devices?pageSize=50" | node -e 'let s="";process.stdin.on("data",d=>s+=d).on("end",()=>{for(const d of JSON.parse(s).items)console.log(`${d.deviceCode}  ${d.status}/${d.health}  data ${d.dataSource}${d.testFaults?" (test faults on)":""}  model ${d.currentModelName??"-"} ${d.currentModelVersion??""}  heartbeat ${d.lastHeartbeatAt??"-"}  cpu ${d.usage?.cpuPercent??"-"} % mem ${d.usage?.memoryPercent??"-"} % disk ${d.usage?.diskPercent??"-"} %`)})'
if [ -n "${1:-}" ]; then
  echo "== rollout $1"
  get "/api/deployments/$1" | node -e 'let s="";process.stdin.on("data",d=>s+=d).on("end",()=>{const j=JSON.parse(s);console.log(j.name+":",j.status,"-",j.latestHealth?.reason??"",`(${j.latestHealth?.inferenceCount??0} inferences, ${j.latestHealth?.failureCount??0} failed)`)})'
fi
echo "== rollbacks"
get "/api/rollbacks?pageSize=10" | node -e 'let s="";process.stdin.on("data",d=>s+=d).on("end",()=>{const r=JSON.parse(s).items;if(!r.length)console.log("none");for(const x of r)console.log(`${x.campaignName}: ${x.fromVersion} -> ${x.toVersion??"none"}  ${x.triggerType}: ${x.triggerReason}  ${x.durationMs} ms, limit ${x.slaSeconds} s, within limit: ${x.withinSla}`)})'
