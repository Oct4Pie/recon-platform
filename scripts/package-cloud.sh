#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
repo="$PWD"
export ReconTargetFramework=net10.0 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export PATH="$HOME/.dotnet:$PATH"
if [[ -x "$HOME/.dotnet/dotnet" ]]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
fi
mkdir -p artifacts/cloud .local/tools10
npm --prefix ui ci
npm --prefix ui run build
(
  cd infra
  dotnet tool install dotnet-ef --version 10.0.15 --tool-path "$repo/.local/tools10" || \
    dotnet tool update dotnet-ef --version 10.0.15 --tool-path "$repo/.local/tools10"
  dotnet publish ../src/Recon.Api -c Release -p:ReconTargetFramework=net10.0 -o "$repo/artifacts/cloud/api"
  dotnet publish ../src/Recon.Functions -c Release -p:ReconTargetFramework=net10.0 -o "$repo/artifacts/cloud/functions"
  "$repo/.local/tools10/dotnet-ef" migrations script --idempotent --no-build --configuration Release \
    --framework net10.0 --project ../src/Recon.Core --startup-project ../src/Recon.Api \
    --output "$repo/artifacts/cloud/migrations.sql"
)
mkdir -p artifacts/cloud/api/wwwroot
rsync -a --delete ui/dist/recon-console/browser/ artifacts/cloud/api/wwwroot/
# ZIP the directories' contents so host.json and Recon.Api.dll sit at the roots.
python3 - <<'PY'
from shutil import make_archive
for name in ("api", "functions"):
    make_archive(f"artifacts/cloud/{name}", "zip", f"artifacts/cloud/{name}")
PY
