#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
source scripts/local-env.sh
mkdir -p .local/logs

started_colima=false
compose_started=false
test_docker_config=
cleanup() {
  local result=$?
  trap - EXIT
  if [[ "$compose_started" == true ]]; then
    if [[ "$result" != 0 ]]; then
      docker compose logs --no-color >.local/logs/test-compose.log 2>&1 || true
    fi
    docker compose down --volumes || result=1
  fi
  if [[ "$started_colima" == true ]]; then
    colima stop recon-platform || result=1
  fi
  if [[ -n "$test_docker_config" ]]; then
    rm -rf "$test_docker_config"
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
    command -v colima >/dev/null &&
    colima list | awk '$1 == "recon-platform" { found = 1 } END { exit !found }'; then
  docker_host="unix://${COLIMA_HOME:-$HOME/.colima}/recon-platform/docker.sock"
  if ! docker --host "$docker_host" info --format '{{.ServerVersion}}' >/dev/null 2>&1; then
    started_colima=true
    colima start recon-platform --activate=false
  fi
else
  docker_host="$(docker context inspect "$(docker context show)" --format '{{.Endpoints.docker.Host}}')"
fi
unset DOCKER_CONTEXT
test_docker_config="$(mktemp -d "$PWD/.local/test-docker.XXXXXX")"
printf '{}\n' > "$test_docker_config/config.json"
export DOCKER_CONFIG="$test_docker_config" DOCKER_HOST="$docker_host" DOCKER_AUTH_CONFIG='{}'
export TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE=/var/run/docker.sock
if ! docker compose version >/dev/null 2>&1 && [[ -x "$compose_plugin" ]]; then
  mkdir -p "$DOCKER_CONFIG/cli-plugins"
  ln -s "$compose_plugin" "$DOCKER_CONFIG/cli-plugins/docker-compose"
fi

export COMPOSE_PROJECT_NAME="recon-test-$$"
export Workers__DisableSchedule=true
export APPLICATIONINSIGHTS_CONNECTION_STRING=
compose_started=true
docker compose up -d --wait --wait-timeout 240
for _ in {1..120}; do
  curl --max-time 2 -fsS http://127.0.0.1:5300/health >/dev/null 2>&1 && break
  sleep 1
done
curl --max-time 2 -fsS http://127.0.0.1:5300/health >/dev/null

dotnet test --logger 'console;verbosity=normal'
./scripts/test-browser.sh
