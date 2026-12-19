#!/usr/bin/env bash
# Builds the edge agent packages for the "Add Device" page of this installation: Windows x64, Linux x64 and Linux ARM64,
# each with the certificate authority of this server (secrets/platform-ca.crt) and its device address (https://EDGEAI_HOST:7443).
# The API serves them from ./downloads (compose.yml: Downloads__Root). Runs in a .NET SDK container: the server needs
# nothing but Docker. update.sh calls it after every update, so the packages always match the installed agent.
#   ./agent-packages.sh
set -euo pipefail
cd "$(dirname "$0")"
[ -s .env ] || { echo "Run setup.sh first" >&2; exit 1; }
[ -s secrets/platform-ca.crt ] || { echo "secrets/platform-ca.crt is missing: run setup.sh first" >&2; exit 1; }
HOST="$(sed -n 's/^EDGEAI_HOST=//p' .env | tail -1)"
[ -n "$HOST" ] || { echo "EDGEAI_HOST is not set in .env" >&2; exit 1; }
REPO="$(realpath ../..)"
mkdir -p downloads
# The packages are built into a folder of their own first: a failed build leaves the packages of the last update in place.
rm -rf downloads.new && mkdir downloads.new
docker run --rm -v "$REPO:/src:ro" -v "$PWD/downloads.new:/out" -v "$PWD/secrets/platform-ca.crt:/ca.crt:ro" \
  -v edgeai-agent-packages-nuget:/root/.nuget/packages -e HOME=/root \
  mcr.microsoft.com/dotnet/sdk:10.0 bash -c '
    set -e
    apt-get update -qq >/dev/null && apt-get install -y -qq zip >/dev/null
    # A copy without the console and the secrets: the build writes bin/ and obj/ next to the sources, which are mounted read-only.
    mkdir /build && tar -C /src --exclude=./.git --exclude=./frontend --exclude=./infrastructure/docker/secrets --exclude=./infrastructure/docker/backups \
      --exclude=./infrastructure/docker/downloads --exclude=./infrastructure/docker/downloads.new --exclude="*/node_modules" -cf - . | tar -C /build -xf -
    cd /build
    bash scripts/package-agent.sh /out --ca /ca.crt --platform-url "https://'"$HOST"':7443" \
      --runtime win-x64 --runtime linux-x64 --runtime linux-arm64
    chmod -R a+rX /out'
# Into the folder the API has mounted (a renamed folder would stay hidden from the running API until it restarts).
# In a container as well: Docker may have created ./downloads for the API, owned by root.
docker run --rm -v "$PWD/downloads.new:/new:ro" -v "$PWD/downloads:/dl" mcr.microsoft.com/dotnet/sdk:10.0 sh -c 'rm -f /dl/* && cp /new/* /dl/ && chmod -R a+rX /dl'
rm -rf downloads.new
echo "Agent packages for https://$HOST:7443 in $(pwd)/downloads:"
ls -l downloads
