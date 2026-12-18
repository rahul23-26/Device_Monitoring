#!/usr/bin/env bash
# Makes the demo snapshot in this folder from a running platform: its database and its model store.
#   PGHOST=localhost PGPORT=5433 PGUSER=postgres ./make-snapshot.sh <database> <platform data folder with storage/ and keys/>
# Needs the PostgreSQL client tools (pg_dump, pg_restore, createdb, dropdb, psql). The source is only read; the cleaning
# happens in a temporary copy on the same server.
# Left out of the snapshot: sign-in sessions, unused enrolment tokens and the administrator's password (every installation
# sets its own at start-up from Bootstrap__AdminPassword). Private keys never leave the source: only the public signing
# keys go along, so that the packages of the snapshot can still be verified.
set -euo pipefail
usage="usage: ./make-snapshot.sh <database> <folder with storage/ and keys/>"
SOURCE="${1:?$usage}"
DATA="$(cd "${2:?$usage}" && pwd)"
ADMIN="${ADMIN_USER:-admin}"
cd "$(dirname "$0")"
[ -d "$DATA/storage" ] && [ -d "$DATA/keys" ] || { echo "$DATA must hold storage/ and keys/" >&2; exit 1; }

WORK_DB="edgeai_snapshot_$(date +%s)"
WORK=.snapshot-work # relative: the PostgreSQL tools on Windows do not understand /tmp paths
rm -rf "$WORK" && mkdir -p "$WORK/files/storage" "$WORK/files/keys"
trap 'dropdb --if-exists "$WORK_DB" >/dev/null 2>&1 || true; rm -rf "$WORK"' EXIT

pg_dump --format=custom --no-owner --no-acl --dbname="$SOURCE" --file="$WORK/source.dump"
createdb "$WORK_DB"
pg_restore --no-owner --no-acl --exit-on-error --dbname="$WORK_DB" "$WORK/source.dump"
psql -X -q -v ON_ERROR_STOP=1 -v admin="$ADMIN" --dbname="$WORK_DB" <<'SQL'
delete from refresh_tokens;
update device_enrollment_tokens set revoked_at = now() where used_at is null and revoked_at is null;
update users set password_hash = '', failed_login_count = 0, locked_until = null where username = :'admin';
SQL
pg_dump --format=custom --compress=9 --no-owner --no-acl --dbname="$WORK_DB" --file=edgeai-demo.dump

cp -R "$DATA/storage/." "$WORK/files/storage/"
cp "$DATA"/keys/*.pub "$WORK/files/keys/"
tar -C "$WORK/files" --owner=0 --group=0 -czf edgeai-demo-files.tgz storage keys

echo "Written: $(pwd)/edgeai-demo.dump ($(du -h edgeai-demo.dump | cut -f1)) and edgeai-demo-files.tgz ($(du -h edgeai-demo-files.tgz | cut -f1))"
