#!/usr/bin/env bash
# Stage "Backend": build, all .NET tests against PostgreSQL (EDGEAI_TEST_DB), known vulnerabilities in packages.
set -euo pipefail
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
logs=artifacts/jenkins; mkdir -p "$logs"
dotnet build EdgeAI.slnx -c Release
dotnet test EdgeAI.slnx -c Release --no-build --logger "console;verbosity=normal" > "$logs/test.log" 2>&1 \
  || { grep -E -A8 "^\s+Failed " "$logs/test.log" | cut -c1-400 | head -60; grep -E "^(Passed|Failed)!|Total tests|Passed:|Failed:" "$logs/test.log"; exit 1; } # the failed tests with their message
grep -E "^Passed!|Total tests|Passed:" "$logs/test.log"
dotnet list EdgeAI.slnx package --vulnerable --include-transitive | tee "$logs/vulnerable.log"
! grep -q "has the following vulnerable" "$logs/vulnerable.log"
