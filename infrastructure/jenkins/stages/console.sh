#!/usr/bin/env bash
# Stage "Console": unit tests, production build, known vulnerabilities in packages that reach the browser.
set -euo pipefail
logs="$PWD/artifacts/jenkins"; mkdir -p "$logs"
cd frontend/edge-ai-dashboard
npm ci --no-audit --no-fund > "$logs/npm.log" 2>&1 || { tail -8 "$logs/npm.log"; exit 1; }
NO_COLOR=1 npx ng test --watch=false > "$logs/console-test.log" 2>&1 || { grep -E "FAIL|Error" "$logs/console-test.log" | head -12; exit 1; }
grep -E "Tests " "$logs/console-test.log"
npx ng build
npm audit --omit=dev --audit-level=high
