#!/usr/bin/env bash
# Publishes the programs of a local installation into $EDGEAI_HOME/bin: API, edge agent, development broker, model tool.
# Stop the running programs first; their files cannot be replaced while they run.
#   scripts/local/build.sh [--console]     --console also builds the Angular console (needs Node.js and frontend/)
set -euo pipefail
. "$(dirname "$0")/env.sh"
cd "$REPO"
dotnet publish src/EdgeAI.API -c Release -o "$H/bin/api" --nologo -v q
# The native build of the agent needs a C++ tool chain; the managed build runs everywhere the .NET runtime is.
dotnet publish src/EdgeAI.EdgeAgent -c Release -o "$H/bin/agent" -p:PublishAot=false --nologo -v q
dotnet publish tools/EdgeAI.DevBroker -c Release -o "$H/bin/broker" --nologo -v q
dotnet publish tools/EdgeAI.ModelForge -c Release -o "$H/bin/forge" --nologo -v q
if [ "${1:-}" = "--console" ]; then
  (cd frontend/edge-ai-dashboard && npm ci && npx ng build)
fi
echo "published to $H/bin"
