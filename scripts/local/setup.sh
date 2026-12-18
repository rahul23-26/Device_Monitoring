#!/usr/bin/env bash
# One-time preparation of a local installation with a real database: folders, a TLS certificate for this machine,
# random secrets, and the login role and empty database on your PostgreSQL server. Can be run again: it creates what
# is missing and changes nothing that exists. No secret is printed; they stay in $EDGEAI_HOME/run.env (not in the repository).
#   scripts/local/setup.sh
set -euo pipefail
. "$(dirname "$0")/env.sh"
mkdir -p "$H"/{tls,ca,keys,storage,agent,logs,models,bin}

if [ ! -f "$H/tls/server.pem" ]; then
  names="DNS:localhost,IP:127.0.0.1"
  case "$EDGEAI_HOST" in
    localhost) ;;
    *[!0-9.]*) names="$names,DNS:$EDGEAI_HOST" ;;
    *) names="$names,IP:$EDGEAI_HOST" ;;
  esac
  # Its own authority: the agent trusts exactly this certificate (Agent:CaCertificateFile), nothing has to be installed.
  openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes -days 365 \
    -keyout "$H/tls/server.key.pem" -out "$H/tls/server.pem" -subj "/CN=$EDGEAI_HOST/O=EdgeAI local" \
    -addext "subjectAltName=$names" -addext "basicConstraints=critical,CA:TRUE" 2>/dev/null
  echo "certificate for $EDGEAI_HOST written"
fi

umask 077
touch "$H/run.env"
secret() { grep -q "^$1=" "$H/run.env" || echo "$1=$2" >> "$H/run.env"; }
secret JWT_KEY "$(openssl rand -hex 48)"
secret ADMIN_PASSWORD "Ea1-$(openssl rand -hex 12)"
secret DB_PASSWORD "$(openssl rand -hex 24)"
[ -f "$H/broker.password" ] || openssl rand -hex 24 > "$H/broker.password"
set -a; . "$H/run.env"; set +a

admin=(-X -q -h "$PGHOST" -p "$PGPORT" -U "$PG_ADMIN_USER" -v ON_ERROR_STOP=1 -v "app_role=$APP_ROLE" -v "app_db=$APP_DB")
"$PSQL" "${admin[@]}" -d postgres -f "$REPO/database/01_database_setup/001_create_role_and_database.sql"
# The password reaches psql through the environment (\getenv, psql 15 or newer): it is in no file of the repository and on
# no command line. Statement logging is switched off for it where the administrator may do that.
set_password() { printf '%s\n' '\getenv pw DB_PASSWORD' "ALTER ROLE :\"app_role\" PASSWORD :'pw';" | PGOPTIONS="$1" "$PSQL" "${admin[@]}" -d postgres; }
set_password "-c log_statement=none" 2>/dev/null || set_password ""
"$PSQL" "${admin[@]}" -d "$APP_DB" -f "$REPO/database/01_database_setup/002_session_defaults.sql"
echo "prepared: $H, database $APP_DB on $PGHOST:$PGPORT, role $APP_ROLE"
