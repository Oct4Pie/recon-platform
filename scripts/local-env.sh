#!/usr/bin/env bash
# Source from the repository root.
export PATH="$PWD/.local/func:$HOME/.dotnet:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export FUNCTIONS_WORKER_RUNTIME=dotnet-isolated
export FUNCTIONS_CORE_TOOLS_TELEMETRY_OPTOUT=1
export ASPNETCORE_ENVIRONMENT=Development APPLICATIONINSIGHTS_CONNECTION_STRING=
export Demo__Enabled=true Demo__Initialize=true
export PLAYWRIGHT_BROWSERS_PATH="$PWD/.local/playwright"
