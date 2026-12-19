#!/usr/bin/env bash
# Service "secrets" of docker-compose.prod.yml. A deployment portal only runs "docker compose up": nobody runs
# infrastructure/docker/setup.sh there. So the first start creates the passwords, keys and certificates of this
# installation, in the volume mounted at $SECRETS_DIR. Files that exist are kept: a restart changes nothing.
# Nothing here comes from the repository, and nothing is written back to it.
#   EDGEAI_ADMIN_PASSWORD   first password of the user "admin". Empty: a random one, shown once in the log of this service.
#   EDGEAI_HOST             optional public name or address of the server, added to the certificate of the device port.
set -euo pipefail
cd "${SECRETS_DIR:-/run/edgeai-secrets}"
umask 022
new() { [ -s "$1" ] || printf '%s' "$2" > "$1"; }

new database-password "$(openssl rand -hex 24)"
new ConnectionStrings__EdgeAi "Host=database;Username=edgeai;Database=edgeai;Password=$(cat database-password)"
new Jwt__SigningKey "$(openssl rand -hex 48)"

if [ ! -s Bootstrap__AdminPassword ]; then
  if [ -n "${EDGEAI_ADMIN_PASSWORD:-}" ]; then
    printf '%s' "$EDGEAI_ADMIN_PASSWORD" > Bootstrap__AdminPassword
    echo "First start: user admin gets the password from EDGEAI_ADMIN_PASSWORD."
  else
    printf 'Edge-%s' "$(openssl rand -hex 10)" > Bootstrap__AdminPassword
    echo "First start: user admin, password $(cat Bootstrap__AdminPassword)   (shown only now: change it after the first sign-in)"
  fi
fi

# A certificate authority with exactly these extensions. From a settings file of its own and not with -addext: some OpenSSL
# versions keep the Basic Constraints of their default settings next to the requested one, and devices reject an authority
# that states them twice.
authority() { # <key> <certificate> <common name>
  printf '[req]\ndistinguished_name=dn\nx509_extensions=ca\nprompt=no\n[dn]\nO=EdgeAI\nCN=%s\n[ca]\nbasicConstraints=critical,CA:TRUE,pathlen:0\nkeyUsage=critical,keyCertSign,cRLSign\nsubjectKeyIdentifier=hash\n' "$3" > authority.cnf
  openssl req -x509 -new -key "$1" -sha256 -days 3650 -config authority.cnf -out "$2"
  rm authority.cnf
}

# Certificate authority for devices. Losing its key means that every device must register again.
[ -s Ca__Local__PrivateKeyPem ] || openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out Ca__Local__PrivateKeyPem 2>/dev/null
[ -s Ca__Local__CertificatePem ] || authority Ca__Local__PrivateKeyPem Ca__Local__CertificatePem "EdgeAI Device CA"

# Server certificate of the device port (7443) from a private authority. Devices in this compose project reach the API as "backend".
if [ ! -s server.crt ]; then
  SAN="DNS:backend,DNS:localhost,IP:127.0.0.1"
  case "${EDGEAI_HOST:-}" in "") ;; *[!0-9.]*) SAN="$SAN,DNS:$EDGEAI_HOST" ;; *) SAN="$SAN,IP:$EDGEAI_HOST" ;; esac
  openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out platform-ca.key 2>/dev/null
  authority platform-ca.key platform-ca.crt "EdgeAI Platform CA"
  openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out server.key 2>/dev/null
  openssl req -new -key server.key -subj "/CN=backend" -out server.csr
  printf 'basicConstraints=CA:FALSE\nkeyUsage=digitalSignature\nextendedKeyUsage=serverAuth\nsubjectAltName=%s\n' "$SAN" > server.ext
  openssl x509 -req -in server.csr -CA platform-ca.crt -CAkey platform-ca.key -CAcreateserial -days 397 -sha256 -extfile server.ext -out server.crt 2>/dev/null
  rm -f server.csr server.ext platform-ca.srl
fi

# Readable by the other containers of this project (database, API, simulated gateways), which run as other users.
chmod 644 ./*
chmod 600 platform-ca.key
echo "Secrets of this installation: ready."
