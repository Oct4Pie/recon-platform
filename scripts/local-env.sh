#!/usr/bin/env bash
# Source from the repository root. These are public emulator credentials only.
export PATH="$PWD/.local/func:$HOME/.dotnet:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export AzureWebJobsStorage='UseDevelopmentStorage=true'
export FUNCTIONS_WORKER_RUNTIME=dotnet-isolated
export FUNCTIONS_CORE_TOOLS_TELEMETRY_OPTOUT=1
export ConnectionStrings__Recon='Server=127.0.0.1,14339;Database=Recon;User ID=sa;Password=LocalRecon!Dev2026;Encrypt=True;TrustServerCertificate=True'
export Storage__Connection="$AzureWebJobsStorage"
export Bus__Connection='Endpoint=sb://127.0.0.1;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;'
export ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://127.0.0.1:5080
export Demo__Enabled=true Demo__Initialize=true
export PLAYWRIGHT_BROWSERS_PATH="$PWD/.local/playwright"
