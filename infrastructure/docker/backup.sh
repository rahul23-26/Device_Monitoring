#!/usr/bin/env bash
# Runs in the backup container: every day a database dump and the model store with the signing keys. "once" makes one backup and ends.
set -euo pipefail
export PGHOST=database PGUSER=edgeai PGDATABASE=edgeai PGPASSWORD
PGPASSWORD="$(cat /run/secrets/database-password)"
umask 077
while true; do
  stamp="$(date -u +%Y%m%dT%H%M%SZ)"
  pg_dump --format=custom --file="/backups/.partial.dump" && pg_restore --list /backups/.partial.dump > /dev/null && mv /backups/.partial.dump "/backups/edgeai-$stamp.dump"
  tar -C /platform -czf /backups/.partial.tgz . && mv /backups/.partial.tgz "/backups/edgeai-$stamp-files.tgz"
  echo "Backup edgeai-$stamp written"
  find /backups -name 'edgeai-*' -mtime "+${BACKUP_DAYS:-14}" -delete
  [ "${1:-}" = once ] && exit 0
  sleep 86400
done
