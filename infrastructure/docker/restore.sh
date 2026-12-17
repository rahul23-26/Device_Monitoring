#!/usr/bin/env bash
# Replaces the database and the model store with a backup. Everything after the backup is lost.
#   ./restore.sh backups/edgeai-20261219T020000Z.dump
set -euo pipefail
DUMP="$(realpath "${1:?usage: ./restore.sh backups/edgeai-<time>.dump}")"
FILES="${DUMP%.dump}-files.tgz"
cd "$(dirname "$0")"
[ -f "$FILES" ] || { echo "Missing $FILES" >&2; exit 1; }
read -r -p "Replace the current data of this platform with $(basename "$DUMP")? Type restore to continue: " answer
[ "$answer" = restore ] || { echo "Nothing was changed."; exit 1; }
docker compose stop api gateway
docker compose exec -T database pg_restore --username=edgeai --dbname=edgeai --clean --if-exists --no-owner --single-transaction < "$DUMP"
docker compose run --rm --no-deps -T --user root --entrypoint sh api -c 'rm -rf /var/lib/edgeai/storage /var/lib/edgeai/keys && tar -C /var/lib/edgeai -xzf - && chown -R $APP_UID /var/lib/edgeai' < "$FILES"
docker compose up -d api gateway
