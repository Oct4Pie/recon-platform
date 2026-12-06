#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p .local
curl -fsSL https://dot.net/v1/dotnet-install.sh -o .local/dotnet-install.sh
bash .local/dotnet-install.sh --channel "${1:-9.0}" --install-dir "$HOME/.dotnet"
