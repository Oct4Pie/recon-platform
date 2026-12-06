#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
source scripts/local-env.sh
mode=${1:---demo}
case "$mode" in
  --demo|--test) ;;
  *) echo 'Usage: scripts/local.sh [--demo|--test]' >&2; exit 2 ;;
esac
mkdir -p .local/logs
api=
fn=

started_colima=false
compose_started=false
local_docker_config=
# Called by the EXIT trap.
# shellcheck disable=SC2329
cleanup() {
  local result=$?
  trap - EXIT
  if [[ -n "$fn" ]]; then
    kill -INT -- "-$fn" 2>/dev/null || true
  fi
  if [[ -n "$api" ]]; then
    kill -TERM "$api" 2>/dev/null || true
  fi
  for _ in {1..10}; do
    if ! { [[ -n "$fn" ]] && kill -0 -- "-$fn" 2>/dev/null; } &&
       ! { [[ -n "$api" ]] && kill -0 "$api" 2>/dev/null; }; then
      break
    fi
    sleep 1
  done
  if [[ -n "$fn" ]]; then
    kill -KILL -- "-$fn" 2>/dev/null || true
    wait "$fn" 2>/dev/null || true
  fi
  if [[ -n "$api" ]]; then
    kill -KILL "$api" 2>/dev/null || true
    wait "$api" 2>/dev/null || true
  fi
  if [[ "$compose_started" == true ]]; then
    if [[ "$result" != 0 ]]; then
      docker compose logs --no-color >.local/logs/compose.log 2>&1 || true
    fi
    docker compose down --volumes || result=1
  fi
  if [[ "$started_colima" == true ]]; then
    local remaining
    if ! remaining=$(docker ps -q); then
      result=1
    elif [[ -z "$remaining" ]]; then
      colima stop recon-platform || result=1
    else
      echo 'The Colima profile still has running containers. Leaving it running.'
    fi
  fi
  if [[ -n "$local_docker_config" ]]; then
    rm -rf "$local_docker_config"
  fi
  exit "$result"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

# Resolve the engine before replacing the Docker config with one for public images.
compose_plugin="$(command -v docker-compose || true)"
if [[ -z "$compose_plugin" ]]; then
  compose_plugin="${DOCKER_CONFIG:-$HOME/.docker}/cli-plugins/docker-compose"
fi
if [[ -z "${DOCKER_CONTEXT:-}" && -n "${DOCKER_HOST:-}" ]]; then
  docker_host="$DOCKER_HOST"
elif [[ -z "${DOCKER_CONTEXT:-}" && "$(uname -s)/$(uname -m)" == Darwin/arm64 ]] &&
    command -v colima >/dev/null && colima list | awk '$1 == "recon-platform" { found = 1 } END { exit !found }'; then
  docker_host="unix://${COLIMA_HOME:-$HOME/.colima}/recon-platform/docker.sock"
  if ! docker --host "$docker_host" info --format '{{.ServerVersion}}' >/dev/null 2>&1; then
    started_colima=true
    colima start recon-platform --activate=false
  fi
else
  docker_host="$(docker context inspect "$(docker context show)" --format '{{.Endpoints.docker.Host}}')"
fi
unset DOCKER_CONTEXT
local_docker_config="$(mktemp -d "$PWD/.local/test-docker.XXXXXX")"
printf '{}\n' > "$local_docker_config/config.json"
export DOCKER_CONFIG="$local_docker_config" DOCKER_HOST="$docker_host" DOCKER_AUTH_CONFIG='{}'
export TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE=/var/run/docker.sock
if ! docker compose version >/dev/null 2>&1 && [[ -x "$compose_plugin" ]]; then
  mkdir -p "$DOCKER_CONFIG/cli-plugins"
  ln -s "$compose_plugin" "$DOCKER_CONFIG/cli-plugins/docker-compose"
fi

export COMPOSE_PROJECT_NAME="recon-${mode#--}-$$"
compose_started=true
# Copy through the engine so a Colima VM does not need the checkout mounted.
docker compose create
docker compose cp infra/servicebus.local.json bus:/ServiceBus_Emulator/ConfigFiles/Config.json
docker compose up -d --wait --wait-timeout 240
bus_port=$(docker compose port bus 5672)
bus_health=$(docker compose port bus 5300)
sql_port=$(docker compose port sql 1433)
blob=$(docker compose port azurite 10000)
queue=$(docker compose port azurite 10001)
table=$(docker compose port azurite 10002)
export ConnectionStrings__Recon="Server=127.0.0.1,${sql_port##*:};Database=Recon;User ID=sa;Password=LocalRecon!Dev2026;Encrypt=True;TrustServerCertificate=True"
export AzureWebJobsStorage="DefaultEndpointsProtocol=http;AccountName=reconlocal;AccountKey=cmVjb24tbG9jYWwtZW11bGF0b3Itb25seQ==;BlobEndpoint=http://$blob/reconlocal;QueueEndpoint=http://$queue/reconlocal;TableEndpoint=http://$table/reconlocal"
export Storage__Connection="$AzureWebJobsStorage"
export Bus__Connection="Endpoint=sb://$bus_port;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"
for _ in {1..120}; do
  curl --max-time 2 -fsS "http://$bus_health/health" >/dev/null 2>&1 && break
  sleep 1
done
curl --max-time 2 -fsS "http://$bus_health/health" >/dev/null

if [[ "$mode" == --test ]]; then
  export Workers__DisableSchedule=true
  dotnet test --logger 'console;verbosity=normal' --logger 'trx;LogFileName=recon.trx' \
    --results-directory "$PWD/.local/logs"
  dotnet build src/Recon.Functions
else
  dotnet build Recon.sln
fi
command -v func >/dev/null || scripts/install-functions.sh
npm --prefix ui ci
npm --prefix ui run build
mkdir -p .local/function-host src/Recon.Api/wwwroot
rsync -a --delete ui/dist/recon-console/browser/ src/Recon.Api/wwwroot/
rsync -a --delete src/Recon.Functions/bin/Debug/net9.0/ .local/function-host/

# Kestrel binds its port atomically. The Functions HTTP listener has no demo endpoints.
export ASPNETCORE_URLS=http://127.0.0.1:0
export Logging__LogLevel__Default=Information
(cd src/Recon.Api && exec dotnet bin/Debug/net9.0/Recon.Api.dll) >.local/logs/api.log 2>&1 &
api=$!
for _ in {1..90}; do
  RECON_URL=$(sed -n 's/.*Now listening on: \(http:\/\/127\.0\.0\.1:[0-9]*\).*/\1/p' .local/logs/api.log | head -1)
  [[ -n "$RECON_URL" ]] && break
  kill -0 "$api" 2>/dev/null || break
  sleep 1
done
export RECON_URL
if [[ -z "$RECON_URL" ]]; then
  cat .local/logs/api.log >&2
  exit 1
fi
curl --max-time 5 -fsS "$RECON_URL/health" >/dev/null
fn_port=$(python3 -c 'import socket; s = socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1])')
# Isolate the host and its worker so both can be stopped if the host hangs.
(cd .local/function-host && exec python3 -c 'import os, sys; os.setsid(); os.execvp(sys.argv[1], sys.argv[1:])' \
  func start --enableAuth --port "$fn_port") >.local/logs/functions.log 2>&1 &
fn=$!
for _ in {1..90}; do
  grep -q 'InboxTrigger: blobTrigger' .local/logs/functions.log && break
  kill -0 "$fn" 2>/dev/null || break
  sleep 1
done
if ! grep -q 'InboxTrigger: blobTrigger' .local/logs/functions.log; then
  cat .local/logs/functions.log >&2
  exit 1
fi

if [[ "$mode" == --test ]]; then
  ./scripts/test-browser.sh
  exit
fi

./scripts/seed-demo.py
echo "Console at $RECON_URL. Logs are in .local/logs. Press Ctrl-C to stop."
while kill -0 "$api" 2>/dev/null && kill -0 "$fn" 2>/dev/null; do sleep 1; done
tail -50 .local/logs/{api,functions}.log >&2
exit 1
