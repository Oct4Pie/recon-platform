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
from codecs import BOM_UTF8
from pathlib import Path
from shutil import make_archive

# Normalize the script for stdin and initialize the session for filtered indexes.
migration = Path("artifacts/cloud/migrations.sql")
session = (
    b"SET ANSI_NULLS ON;\n"
    b"SET ANSI_PADDING ON;\n"
    b"SET ANSI_WARNINGS ON;\n"
    b"SET ARITHABORT ON;\n"
    b"SET CONCAT_NULL_YIELDS_NULL ON;\n"
    b"SET QUOTED_IDENTIFIER ON;\n"
    b"SET NUMERIC_ROUNDABORT OFF;\n"
    b"SET XACT_ABORT ON;\n"
    b"GO\n"
)
migration.write_bytes(session + migration.read_bytes().removeprefix(BOM_UTF8))

for name in ("api", "functions"):
    make_archive(f"artifacts/cloud/{name}", "zip", f"artifacts/cloud/{name}")
PY
