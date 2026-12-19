#!/usr/bin/env bash
# Service demo-data of compose.yml: runs before the API on every start and loads the demo snapshot into an EMPTY database
# only, so a fresh clone starts with the data of the demo platform. A database that holds tables is never touched.
#   EDGEAI_DEMO_DATA=none in .env starts an empty platform instead (only the reference data and the administrator).
# The snapshot: edgeai-demo.dump (database) and edgeai-demo-files.tgz (model store and the public key its packages were
# signed with). The administrator gets the password of this installation (secrets/Bootstrap__AdminPassword) when the API starts.
set -euo pipefail
export PGHOST=database PGUSER=edgeai PGDATABASE=edgeai PGPASSWORD
PGPASSWORD="$(cat /run/secrets/database-password)"

if [ "${EDGEAI_DEMO_DATA:-snapshot}" != snapshot ]; then
  echo "Demo snapshot: not loaded (EDGEAI_DEMO_DATA=${EDGEAI_DEMO_DATA})"
  exit 0
fi

tables="$(psql -X -t -A -c "select count(*) from pg_tables where schemaname = 'public'")"
if [ "$tables" != 0 ]; then
  echo "Demo snapshot: the database already holds data, nothing loaded"
  exit 0
fi

for f in edgeai-demo.dump edgeai-demo-files.tgz; do
  [ -s "/demo-data/$f" ] || { echo "Demo snapshot: /demo-data/$f is missing" >&2; exit 1; }
done

# Files first: if the database load fails, the next start finds the database empty and repeats both.
echo "Demo snapshot: model store"
tar -xzf /demo-data/edgeai-demo-files.tgz -C /platform --no-same-owner
chown -R "${APP_UID:-1654}:${APP_UID:-1654}" /platform # the user of the API image

echo "Demo snapshot: database"
pg_restore --no-owner --no-acl --exit-on-error --single-transaction --dbname=edgeai /demo-data/edgeai-demo.dump

# The device certificates in the snapshot were issued by the authority of the installation it was taken from. This installation
# has its own authority, so none of them can ever be presented here. Revoked, so that the same device codes can register again
# (the simulated gateways do); without this the platform answers "already holds an active certificate".
psql -X -q -v ON_ERROR_STOP=1 -c "update device_certificates set status = 'Revoked', revoked_at = now(), revocation_reason = 'Issued by the installation the demo snapshot was taken from' where status = 'Active'"
echo "Demo snapshot: loaded"
