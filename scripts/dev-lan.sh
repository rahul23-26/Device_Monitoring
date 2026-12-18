#!/usr/bin/env bash
# Prepares this development machine so that real devices on the same network can register and report.
#
#   scripts/dev-lan.sh <LAN address of this machine> [--runtime win-x64|linux-x64]... [--no-package]
#   e.g. scripts/dev-lan.sh 172.20.1.40 --runtime win-x64
#
# Then start the API with:  dotnet run --project src/EdgeAI.API --launch-profile lan
#
# What it does (it can be repeated; existing keys are kept):
#  1. A private platform CA and a TLS certificate for <address>, localhost and 127.0.0.1, in src/EdgeAI.API/.local/tls.
#     A new certificate is made only when the address is not in the current one. Devices trust the CA, not the name alone.
#  2. Machine-local settings in user-secrets (nothing in git): the certificate for Kestrel, the address handed to agents,
#     a signing key directory (packages stay verifiable after a restart) and the folder the "Add Device" page downloads from.
#  3. The agent package for each runtime (default win-x64), with the platform CA inside, via scripts/package-agent.sh.
#
# Runs in Git Bash on Windows and in bash on Linux. Needs openssl and the .NET 10 SDK.
set -euo pipefail

usage() { sed -n '2,15p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
[ $# -ge 1 ] || usage
ADDRESS="$1"; shift
PACKAGE=1 RUNTIMES=()
while [ $# -gt 0 ]; do
  case "$1" in
    --runtime) RUNTIMES+=(--runtime "${2:?}"); shift 2 ;;
    --no-package) PACKAGE=0; shift ;;
    *) usage ;;
  esac
done
[[ "$ADDRESS" =~ ^[0-9]{1,3}(\.[0-9]{1,3}){3}$ ]] || { echo "Give the IPv4 address devices use to reach this machine, e.g. 172.20.1.40 (not localhost)" >&2; exit 1; }
case "$ADDRESS" in 127.*|0.0.0.0) echo "$ADDRESS cannot be reached from another device" >&2; exit 1 ;; esac
command -v openssl >/dev/null || { echo "openssl is required (Git Bash includes it)" >&2; exit 1; }
command -v dotnet >/dev/null || { echo "The .NET 10 SDK is required" >&2; exit 1; }

REPO="$(cd "$(dirname "$0")/.." && pwd)"
API="$REPO/src/EdgeAI.API"
LOCAL="$API/.local"
TLS="$LOCAL/tls"
PORT=7443
PLATFORM_URL="https://$ADDRESS:$PORT"
# Git Bash and MSYS2 rewrite arguments that start with "/" (such as -subj "/CN=...") into Windows paths.
export MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*'
# Paths for Windows programs (dotnet) when running in Git Bash.
native() { if command -v cygpath >/dev/null; then cygpath -m "$1"; else printf '%s' "$1"; fi; }

mkdir -p "$TLS"
cd "$TLS"
umask 077

if [ ! -s platform-ca.key ] || [ ! -s platform-ca.crt ]; then
  echo "Creating the platform CA ..."
  openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out platform-ca.key 2>/dev/null
  openssl req -x509 -new -key platform-ca.key -sha256 -days 3650 -subj "/O=EdgeAI Development/CN=EdgeAI Development Platform CA" \
    -addext "basicConstraints=critical,CA:TRUE,pathlen:0" -addext "keyUsage=critical,keyCertSign,cRLSign" -out platform-ca.crt
  rm -f server.crt server.key # a server certificate of an older CA would no longer be trusted
fi

if [ -s server.crt ] && openssl x509 -in server.crt -noout -ext subjectAltName 2>/dev/null | grep -q "IP Address:$ADDRESS\$\|IP Address:$ADDRESS," \
   && openssl x509 -in server.crt -noout -checkend 2592000 >/dev/null; then
  echo "Keeping the server certificate: it already covers $ADDRESS"
else
  echo "Creating a server certificate for $ADDRESS ..."
  HOSTNAME_DNS="$(hostname 2>/dev/null | tr -cd 'A-Za-z0-9.-')"
  SAN="IP:$ADDRESS,DNS:localhost,IP:127.0.0.1"
  [ -z "$HOSTNAME_DNS" ] || SAN="$SAN,DNS:$HOSTNAME_DNS"
  openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out server.key 2>/dev/null
  openssl req -new -key server.key -subj "/CN=$ADDRESS" -out server.csr
  printf 'basicConstraints=CA:FALSE\nkeyUsage=critical,digitalSignature\nextendedKeyUsage=serverAuth\nsubjectAltName=%s\n' "$SAN" > server.ext
  openssl x509 -req -in server.csr -CA platform-ca.crt -CAkey platform-ca.key -CAcreateserial -days 397 -sha256 -extfile server.ext -out server.crt 2>/dev/null
  rm -f server.csr server.ext
fi
cd "$REPO"

echo "Writing machine-local settings (user-secrets) ..."
secret() { dotnet user-secrets set "$1" "$2" --project "$(native "$API")" >/dev/null; }
secret "Kestrel:Certificates:Default:Path" "$(native "$TLS/server.crt")"
secret "Kestrel:Certificates:Default:KeyPath" "$(native "$TLS/server.key")"
secret "Agent:ApiBaseUrl" "$PLATFORM_URL"
secret "Signing:Local:KeyDirectory" "$(native "$LOCAL/signing")"
secret "Downloads:Root" "$(native "$LOCAL/downloads")"

if [ "$PACKAGE" = 1 ]; then
  "$REPO/scripts/package-agent.sh" "$LOCAL/downloads" --ca "$TLS/platform-ca.crt" --platform-url "$PLATFORM_URL" "${RUNTIMES[@]}"
fi

cat <<EOF

Ready. Devices reach this machine at $PLATFORM_URL.
  Start the API:     dotnet run --project src/EdgeAI.API --launch-profile lan
  Firewall:          TCP $PORT must be open for inbound connections (Windows: New-NetFirewallRule, as administrator).
  Check on a device: curl --cacert platform-ca.pem $PLATFORM_URL/health/live   (200 means reachable and trusted)
  Add Device page:   Platform address = $PLATFORM_URL
Packages signed before this setup used a temporary key: package and sign them again.
EOF
