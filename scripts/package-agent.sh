#!/usr/bin/env bash
# Builds the edge agent packages that the "Add Device" page offers for download.
#
#   scripts/package-agent.sh <output folder> [--ca <platform certificate .pem>] [--runtime win-x64|linux-x64|linux-arm64]... [--platform-url https://host:7443]
#
# For each runtime (default: all three): publishes EdgeAI.EdgeAgent self-contained (no .NET needed on the device), adds the
# platform's TLS certificate as platform-ca.pem and a README, and zips it as edgeai-agent-<system>-<arch>.zip.
# Then writes agents.json, which the page reads. Point the API at the folder with Downloads:Root (Downloads__Root).
# The package holds no secret: the one-time registration key is only in the start file the page creates per device.
#
# Runs in Git Bash on Windows and in bash on Linux. Needs the .NET 10 SDK; zips with "zip" or, on Windows, its own tar.exe.
set -euo pipefail

usage() { sed -n '2,10p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
[ $# -ge 1 ] || usage
OUT="$1"; shift
CA="" PLATFORM_URL="" RUNTIMES=()
while [ $# -gt 0 ]; do
  case "$1" in
    --ca) CA="${2:?}"; shift 2 ;;
    --runtime) RUNTIMES+=("${2:?}"); shift 2 ;;
    --platform-url) PLATFORM_URL="${2:?}"; shift 2 ;;
    *) usage ;;
  esac
done
[ ${#RUNTIMES[@]} -gt 0 ] || RUNTIMES=(win-x64 linux-x64 linux-arm64)

REPO="$(cd "$(dirname "$0")/.." && pwd)"
PROJECT="$REPO/src/EdgeAI.EdgeAgent/EdgeAI.EdgeAgent.csproj"
[ -f "$PROJECT" ] || { echo "Agent project not found: $PROJECT" >&2; exit 1; }
[ -z "$CA" ] || [ -f "$CA" ] || { echo "Certificate not found: $CA" >&2; exit 1; }
[ -z "$PLATFORM_URL" ] || [[ "$PLATFORM_URL" =~ ^https://[A-Za-z0-9.-]+(:[0-9]{1,5})?$ ]] || { echo "--platform-url must look like https://host:7443" >&2; exit 1; }
for rid in "${RUNTIMES[@]}"; do
  case "$rid" in win-x64|linux-x64|linux-arm64) ;; *) echo "Unsupported runtime $rid: use win-x64, linux-x64 or linux-arm64" >&2; exit 1 ;; esac
done
mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"

# Paths for Windows programs (dotnet, tar.exe) when running in Git Bash.
native() { if command -v cygpath >/dev/null; then cygpath -w "$1"; else printf '%s' "$1"; fi; }

# The zip must use "/" between folders: PowerShell 5 (Compress-Archive) writes "\", and unzip on Linux then creates one file
# named "bin\edgeai-agent" instead of the folder bin. Windows' own tar.exe (bsdtar, Windows 10 1803 and later) writes "/".
# A zip made on Windows carries no Unix file modes; start-agent.sh makes bin/edgeai-agent executable itself.
WINTAR="${SYSTEMROOT:-${SystemRoot:-C:/Windows}}/System32/tar.exe"
if command -v cygpath >/dev/null; then WINTAR="$(cygpath -u "$WINTAR")"; fi
zip_folder() { # <folder> <zip file>
  if command -v zip >/dev/null; then
    (cd "$1" && zip -qr -X "$2" .)
  elif [ -f "$WINTAR" ]; then
    (cd "$1" && "$WINTAR" -a -c -f "$(native "$2")" -- *)
  else
    echo "Neither zip nor Windows' tar.exe is available to create $2" >&2; exit 1
  fi
}

STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT
for rid in "${RUNTIMES[@]}"; do
  arch="${rid#*-}"
  name="edgeai-agent-${rid/win/windows}.zip"
  dir="$STAGE/$rid"
  echo "Building the agent for $rid ..."
  # Native AOT needs the C++ tools of each target system; a self-contained build runs the same code without them.
  dotnet publish "$(native "$PROJECT")" -c Release -r "$rid" --self-contained true -p:PublishAot=false -p:DebugType=none \
    -o "$(native "$dir/bin")" --nologo -v quiet
  if [ "${rid%%-*}" = win ]; then exe=edgeai-agent.exe; else exe=edgeai-agent; fi
  [ -f "$dir/bin/$exe" ] || { echo "The build for $rid produced no bin/$exe" >&2; exit 1; }
  [ -z "$CA" ] || cp "$CA" "$dir/platform-ca.pem"
  if [ "${rid%%-*}" = win ]; then
    cat > "$dir/README.txt" <<EOF
EdgeAI edge agent (Windows $arch)

1. Extract this package on the device, for example to C:\edgeai-agent.
2. Put the start file from the "Add Device" page (start-agent.cmd) into the same folder, next to the folder "bin".
3. Run start-agent.cmd once. The device registers itself and appears in the console.
   - Run as administrator (right-click, "Run as administrator"): the agent becomes a Windows service. It runs from the start of
     Windows, also when nobody signs in, and Windows starts it again after a crash. The right choice for servers and kiosks.
   - Run normally: the agent runs in the background and starts whenever you sign in to Windows.

   start-agent.cmd /status   whether it runs, and the end of its log
   start-agent.cmd /stop     stops it
   start-agent.cmd /remove   stops it and no longer starts it with Windows (as administrator for a service)
   start-agent.cmd /console  runs it in the window, to watch it

The start file contains a key for one registration. Do not share it.
The folder "data" is created on the first start: identity of the device, its models, buffered results and logs (data\logs).
EOF
  else
    cat > "$dir/README.txt" <<EOF
EdgeAI edge agent (Linux $arch)

1. Extract this package on the device:
     sudo mkdir -p /opt/edgeai-agent && sudo unzip -o edgeai-agent-linux-$arch.zip -d /opt/edgeai-agent
   (no unzip? sudo apt install unzip, or: sudo dnf install unzip)
2. Put the start file from the "Add Device" page (start-agent.sh) into the same folder, next to the folder "bin".
3. Run it once:
     sudo sh /opt/edgeai-agent/start-agent.sh
   With sudo on a system with systemd (Ubuntu, Debian, Raspberry Pi OS, RHEL, ...) the agent becomes the service
   edgeai-agent-<device code>: it starts with the machine and systemd starts it again after a crash.
   Without sudo it runs in the background and starts with the machine through the crontab of the user.

   sh start-agent.sh status    whether it runs (systemctl status / journalctl -u edgeai-agent-<code> for the service)
   sh start-agent.sh stop      stops it
   sh start-agent.sh remove    stops it and no longer starts it with the machine (with sudo for the service)
   sh start-agent.sh console   runs it in the terminal, to watch it

The start file contains a key for one registration. Do not share it.
The folder "data" is created on the first start: identity of the device, its models, buffered results and logs (data/logs).
EOF
  fi
  rm -f "$OUT/$name.partial.zip"
  zip_folder "$dir" "$OUT/$name.partial.zip"
  mv -f "$OUT/$name.partial.zip" "$OUT/$name"
  echo "  $name ($(du -h "$OUT/$name" | cut -f1))"
done

# agents.json lists every package in the folder and keeps an earlier platform address unless a new one is given.
if [ -z "$PLATFORM_URL" ] && [ -f "$OUT/agents.json" ]; then
  PLATFORM_URL="$(sed -n 's/.*"platformUrl": *"\([^"]*\)".*/\1/p' "$OUT/agents.json" | head -1)"
fi
entries=()
[ -z "$PLATFORM_URL" ] || entries+=("\"platformUrl\": \"$PLATFORM_URL\"")
[ -f "$OUT/edgeai-agent-windows-x64.zip" ] && entries+=("\"windows\": \"edgeai-agent-windows-x64.zip\"")
[ -f "$OUT/edgeai-agent-linux-x64.zip" ] && entries+=("\"linux\": \"edgeai-agent-linux-x64.zip\"")
[ -f "$OUT/edgeai-agent-linux-arm64.zip" ] && entries+=("\"linuxArm64\": \"edgeai-agent-linux-arm64.zip\"")
{ printf '{\n'; for i in "${!entries[@]}"; do printf '  %s%s\n' "${entries[$i]}" "$([ "$i" -lt $((${#entries[@]} - 1)) ] && echo ,)"; done; printf '}\n'; } > "$OUT/agents.json"

echo
echo "Done. Start the API with Downloads__Root=$(native "$OUT") to offer the packages on the Add Device page."
