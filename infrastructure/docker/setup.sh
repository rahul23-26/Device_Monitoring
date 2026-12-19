#!/usr/bin/env bash
# Prepares a server: random passwords and keys, certificates and .env. Existing files are kept, so it can be repeated.
#   ./setup.sh edge.example.org        or        ./setup.sh 10.1.2.3
# An official certificate can be used instead: put server.crt (full chain) and server.key into secrets/ first.
set -euo pipefail
# Git Bash on Windows rewrites arguments that start with / into Windows paths (-subj "/O=EdgeAI/..."): not here.
export MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*'
cd "$(dirname "$0")"
HOST="${1:?usage: ./setup.sh <host name or IP address of this server>}"
command -v openssl >/dev/null || { echo "openssl is required" >&2; exit 1; }
command -v docker >/dev/null || { echo "docker is required" >&2; exit 1; }

# Only the owner can enter the folder. The files themselves are readable because containers run as other users.
umask 022
mkdir -p secrets backups
chmod 700 secrets backups
new() { [ -s "secrets/$1" ] || printf '%s' "$2" > "secrets/$1"; }

new database-password "$(openssl rand -hex 24)"
new ConnectionStrings__EdgeAi "Host=database;Username=edgeai;Database=edgeai;Password=$(cat secrets/database-password)"
new Jwt__SigningKey "$(openssl rand -hex 48)"
# AI assistant (module 30): put the Anthropic API key into secrets/Assistant__ApiKey to switch it on. Empty = off.
new Assistant__ApiKey ""
new Bootstrap__AdminPassword "Edge-$(openssl rand -hex 10)"
new Mqtt__Password "$(openssl rand -hex 24)"
new grafana-password "$(openssl rand -hex 16)"

if [ ! -s secrets/broker-passwords ]; then
  docker run --rm --entrypoint sh -e P="$(cat secrets/Mqtt__Password)" eclipse-mosquitto:2.0 -c 'mosquitto_passwd -b -c /tmp/p edgeai-api "$P" >/dev/null && cat /tmp/p' > secrets/broker-passwords
fi

# A certificate authority of this installation, with exactly these extensions. Not with -addext: OpenSSL 1.1.1 (older Git for Windows)
# keeps the Basic Constraints of its own settings next to the requested one, and devices and the API reject an authority that states them twice.
authority() { # <key> <certificate> <common name>
  printf '[req]\ndistinguished_name=dn\nx509_extensions=ca\nprompt=no\n[dn]\nO=EdgeAI\nCN=%s\n[ca]\nbasicConstraints=critical,CA:TRUE,pathlen:0\nkeyUsage=critical,keyCertSign,cRLSign\nsubjectKeyIdentifier=hash\n' "$3" > secrets/authority.cnf
  openssl req -x509 -new -key "secrets/$1" -sha256 -days 3650 -config secrets/authority.cnf -out "secrets/$2"
  rm secrets/authority.cnf
}
# An authority that an earlier version of this script wrote that way. Issued again with its own key, everything it signed stays valid.
twice() { [ -s "secrets/$1" ] && [ "$(openssl x509 -in "secrets/$1" -noout -text | grep -c 'X509v3 Basic Constraints')" -gt 1 ]; }
REPAIRED=""

# Certificate authority for devices. Losing its key means that every device must register again: keep a backup.
[ -s secrets/Ca__Local__PrivateKeyPem ] || openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out secrets/Ca__Local__PrivateKeyPem 2>/dev/null
if twice Ca__Local__CertificatePem; then
  REPAIRED="$REPAIRED secrets/Ca__Local__CertificatePem"
  authority Ca__Local__PrivateKeyPem Ca__Local__CertificatePem "EdgeAI Device CA"
elif [ ! -s secrets/Ca__Local__CertificatePem ]; then # separate step: a run that stopped after the key still gets its certificate
  authority Ca__Local__PrivateKeyPem Ca__Local__CertificatePem "EdgeAI Device CA"
fi

# Server certificate from a private authority, unless an official one was provided.
if [ ! -s secrets/server.crt ]; then
  case "$HOST" in *[!0-9.]*) SAN="DNS:$HOST" ;; *) SAN="IP:$HOST" ;; esac
  openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out secrets/platform-ca.key 2>/dev/null
  authority platform-ca.key platform-ca.crt "EdgeAI Platform CA"
  openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out secrets/server.key 2>/dev/null
  openssl req -new -key secrets/server.key -subj "/CN=$HOST" -out secrets/server.csr
  printf 'basicConstraints=CA:FALSE\nkeyUsage=digitalSignature\nextendedKeyUsage=serverAuth\nsubjectAltName=%s,DNS:localhost,IP:127.0.0.1\n' "$SAN" > secrets/server.ext
  openssl x509 -req -in secrets/server.csr -CA secrets/platform-ca.crt -CAkey secrets/platform-ca.key -CAcreateserial -days 397 -sha256 -extfile secrets/server.ext -out secrets/server.crt 2>/dev/null
  rm secrets/server.csr secrets/server.ext
elif [ -s secrets/platform-ca.key ] && twice platform-ca.crt; then # the server certificate stays: it was signed with this key
  REPAIRED="$REPAIRED secrets/platform-ca.crt"
  authority platform-ca.key platform-ca.crt "EdgeAI Platform CA"
fi
[ -s secrets/platform-ca.crt ] || cp secrets/server.crt secrets/platform-ca.crt # official certificate: agents also trust the system store
chmod 644 secrets/*
chmod 600 secrets/platform-ca.key 2>/dev/null || true

[ -f .env ] || printf '# Settings of this server. Secrets are in secrets/.\nEDGEAI_HOST=%s\n' "$HOST" > .env
if [ -n "$REPAIRED" ]; then
  echo "Issued again with the same key, because OpenSSL 1.1.1 had written the Basic Constraints twice:$REPAIRED"
  echo "Devices and the API rejected such an authority. Start the API again (docker compose restart api) and give devices the new secrets/platform-ca.crt."
fi
echo "Ready. Start:          docker compose up -d --build"
echo "Console:               https://$HOST/   user: admin   password: in $(pwd)/secrets/Bootstrap__AdminPassword"
echo "Change the password after the first sign-in and keep a copy of $(pwd)/secrets in a safe place."
