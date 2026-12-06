#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../ui"
: "${RECON_URL:?Run scripts/test.sh to start the local stack.}"
npm run lint
npm run typecheck
if [[ "${CI:-}" == true && "$(uname -s)" == Linux ]]; then
  npx --no-install playwright install --with-deps chromium
else
  npx --no-install playwright install chromium
fi
npm test
