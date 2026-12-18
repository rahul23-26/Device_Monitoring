# Settings shared by the scripts in this folder. Sourced, not run. Set any of these in the environment to override.
#
#   EDGEAI_HOME   folder for everything the local installation creates (secrets, certificates, programs, data, logs)
#   EDGEAI_HOST   name under which devices reach this machine; "localhost" for an agent on the same machine
#   PGHOST PGPORT PG_ADMIN_USER   the PostgreSQL server and an administrator on it (password: PGPASSWORD, pgpass or prompt)
#   APP_DB APP_ROLE               database and login role of the platform; both are created by setup.sh
#   PSQL          path of psql when it is not on the PATH
export MSYS_NO_PATHCONV=1   # Git Bash on Windows: do not rewrite /arguments of native programs

# Folder as the native programs see it (D:/... in Git Bash, /home/... on Linux).
native() { (cd "$1" && (pwd -W 2>/dev/null || pwd)); }

REPO=$(native "$(dirname "${BASH_SOURCE[0]}")/../..")
mkdir -p "${EDGEAI_HOME:-$HOME/edgeai-local}"
H=$(native "${EDGEAI_HOME:-$HOME/edgeai-local}")

EDGEAI_HOST=${EDGEAI_HOST:-localhost}
API_BIND=${API_BIND:-localhost}          # 0.0.0.0 to accept devices from the network
API_PORT=${API_PORT:-9443}
MQTT_BIND=${MQTT_BIND:-127.0.0.1}        # 0.0.0.0 to accept devices from the network
MQTT_DEVICE_PORT=${MQTT_DEVICE_PORT:-9883}
MQTT_PLATFORM_PORT=${MQTT_PLATFORM_PORT:-9884}
API=https://localhost:$API_PORT

export PGHOST=${PGHOST:-localhost} PGPORT=${PGPORT:-5432}
PG_ADMIN_USER=${PG_ADMIN_USER:-postgres}
APP_DB=${APP_DB:-edgeai_dev}
APP_ROLE=${APP_ROLE:-edgeai_app}
PSQL=${PSQL:-psql}

# A .NET SDK installed for this user only (dotnet-install) wins over an older one of the machine.
if [ -x "$HOME/.dotnet/dotnet" ] || [ -x "$HOME/.dotnet/dotnet.exe" ]; then
  export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"
fi

# Reads one field of a JSON document on standard input: J id, J devices.online
J() { node -e 'let s="";process.stdin.on("data",d=>s+=d).on("end",()=>{let v;try{v=JSON.parse(s)}catch{process.exit(0)}for(const k of process.argv[1].split("."))v=v?.[k];process.stdout.write(v===undefined||v===null?"":typeof v==="object"?JSON.stringify(v):String(v))})' "$1"; }
# The id of the entry of a list whose field has a value: FIND code GATEWAY_X64
FIND() { node -e 'let s="";process.stdin.on("data",d=>s+=d).on("end",()=>{let j;try{j=JSON.parse(s)}catch{process.exit(0)}const m=(j.items||j).find(m=>m[process.argv[1]]===process.argv[2]);process.stdout.write(m?m.id:"")})' "$1" "$2"; }

# Signs in as the first administrator and fills TOKEN. The password is read from the secrets file, never shown.
sign_in() {
  set -a; . "$H/run.env"; set +a
  TOKEN=$(curl -sk -X POST "$API/api/auth/login" -H "Content-Type: application/json" -d "{\"username\":\"admin\",\"password\":\"$ADMIN_PASSWORD\"}" | J accessToken)
  [ -n "$TOKEN" ] || { echo "Sign-in failed. Is the platform running on $API?" >&2; return 1; }
  auth=(-H "Authorization: Bearer $TOKEN")
}
post() { curl -sk -X POST "$API$1" "${auth[@]}" -H "Content-Type: application/json" ${2:+-d "$2"}; }
get() { curl -sk "$API$1" "${auth[@]}"; }
