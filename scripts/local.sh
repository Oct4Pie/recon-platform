#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
source scripts/local-env.sh
command -v dotnet >/dev/null || { echo 'Install the .NET 9 SDK or use scripts/install-dotnet.sh.' >&2; exit 1; }
command -v func >/dev/null || scripts/install-functions.sh
docker compose up -d --wait
npm --prefix ui ci
npm --prefix ui run build
dotnet build Recon.sln
mkdir -p .local/logs .local/function-host src/Recon.Api/wwwroot
rsync -a --delete ui/dist/recon-console/browser/ src/Recon.Api/wwwroot/
rsync -a --delete src/Recon.Functions/bin/Debug/net9.0/ .local/function-host/
for _ in {1..60}; do
  curl -fsS http://127.0.0.1:5300/health >/dev/null 2>&1 && break
  sleep 1
done
curl -fsS http://127.0.0.1:5300/health >/dev/null
dotnet run --no-build --project src/Recon.Api >.local/logs/api.log 2>&1 &
api=$!
fn=
# Called by the EXIT trap.
# shellcheck disable=SC2329
cleanup() {
  kill "$api" 2>/dev/null || true
  if [[ -n "$fn" ]]; then
    kill -INT "$fn" 2>/dev/null || true
    for _ in {1..5}; do
      kill -0 "$fn" 2>/dev/null || break
      sleep 1
    done
    kill -KILL "$fn" 2>/dev/null || true
    wait "$fn" 2>/dev/null || true
  fi
  wait "$api" 2>/dev/null || true
}
trap cleanup EXIT
trap 'exit 130' INT TERM
for _ in {1..60}; do
  curl -fsS http://127.0.0.1:5080/health >/dev/null 2>&1 && break
  kill -0 "$api" 2>/dev/null || { cat .local/logs/api.log >&2; exit 1; }
  sleep 1
done
curl -fsS http://127.0.0.1:5080/health >/dev/null
(cd .local/function-host && exec func start --enableAuth --port "${RECON_FUNCTIONS_PORT:-7071}") >.local/logs/functions.log 2>&1 &
fn=$!
echo 'Console at http://127.0.0.1:5080. Logs are in .local/logs.'
while kill -0 "$api" 2>/dev/null && kill -0 "$fn" 2>/dev/null; do sleep 1; done
tail -50 .local/logs/{api,functions}.log >&2
exit 1
