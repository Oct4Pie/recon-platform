#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
source scripts/local-env.sh
command -v func >/dev/null || scripts/install-functions.sh
mkdir -p .local/logs
: > .local/logs/functions.log
./scripts/local.sh >.local/logs/local.log 2>&1 &
local_stack=$!
# Called by the EXIT trap.
# shellcheck disable=SC2329
cleanup() {
  kill "$local_stack" 2>/dev/null || true
  wait "$local_stack" 2>/dev/null || true
}
trap cleanup EXIT
trap 'exit 130' INT TERM
for _ in {1..180}; do
  if grep -q 'InboxTrigger: blobTrigger' .local/logs/functions.log 2>/dev/null &&
    curl -fsS http://127.0.0.1:5080/health >/dev/null 2>&1; then
    npm --prefix ui run lint
    npm --prefix ui run typecheck
    if [[ "${CI:-}" == true && "$(uname -s)" == Linux ]]; then
      (cd ui && npx --no-install playwright install --with-deps chromium)
    else
      (cd ui && npx --no-install playwright install chromium)
    fi
    npm --prefix ui test
    exit
  fi
  kill -0 "$local_stack" 2>/dev/null || break
  sleep 1
done
tail -60 .local/logs/{local,api,functions}.log >&2
exit 1
