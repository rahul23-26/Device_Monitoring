#!/usr/bin/env bash
# Runs one stage script in a container of the given image. The workspace is mounted under its own path, and files the
# container wrote as root are given back to the user of Jenkins.
#   in-image.sh <image> <script> [options of docker run ...]
set -euo pipefail
image="$1"; script="$2"; shift 2
docker run --rm --network host -v "$WORKSPACE:$WORKSPACE" -w "$WORKSPACE" -e OWNER="$(id -u):$(id -g)" "$@" "$image" \
  bash -c 'bash "$0"; result=$?; chown -R "$OWNER" . 2>/dev/null; exit $result' "$script"
