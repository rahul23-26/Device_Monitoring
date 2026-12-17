#!/usr/bin/env bash
# Installs the checked-out version on this server: backup first, then new images. Secrets and data stay in the installation folder.
#   ./update.sh /opt/edgeai        (the folder where setup.sh was run; it holds a copy of the repository)
set -euo pipefail
TARGET="$(realpath "${1:?usage: ./update.sh <installation folder>}")"
SOURCE="$(realpath "$(dirname "$0")/../..")"
cd "$TARGET/infrastructure/docker"
[ -s .env ] || { echo "Run setup.sh in $TARGET first" >&2; exit 1; }
docker compose run --rm backup once
if [ "$SOURCE" != "$TARGET" ]; then
  tar -C "$SOURCE" --exclude=.git --exclude=node_modules --exclude=infrastructure/docker/secrets --exclude=infrastructure/docker/backups --exclude=infrastructure/docker/.env -cf - . | tar -C "$TARGET" -xf -
fi
docker compose build
docker compose up -d --wait --wait-timeout 300
echo "Updated. To return: check out the previous version, run this script again and, if the database changed, ./restore.sh with the backup made above."
