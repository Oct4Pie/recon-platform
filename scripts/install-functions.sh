#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
version=4.8.0
case "$(uname -s)/$(uname -m)" in
  Darwin/arm64) platform=osx-arm64 ;;
  Darwin/x86_64) platform=osx-x64 ;;
  Linux/x86_64) platform=linux-x64 ;;
  Linux/aarch64) platform=linux-arm64 ;;
  *) echo "Install Azure Functions Core Tools 4 and put func on PATH." >&2; exit 1 ;;
esac
mkdir -p .local/func
url="https://github.com/Azure/azure-functions-core-tools/releases/download/$version/Azure.Functions.Cli.$platform.$version.zip"
curl -fsSL --retry 3 "$url" -o .local/func.zip
unzip -oq .local/func.zip -d .local/func
chmod +x .local/func/func
.local/func/func --version
