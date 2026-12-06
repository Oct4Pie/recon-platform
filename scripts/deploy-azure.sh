#!/usr/bin/env bash
# Intended for the manually dispatched Azure deployment workflow.
set -euo pipefail
cd "$(dirname "$0")/.."
: "${AZURE_RESOURCE_GROUP:?}" "${AZURE_LOCATION:?}" "${ENTRA_API_CLIENT_ID:?}" "${ENTRA_SPA_CLIENT_ID:?}"
: "${SQL_ADMIN_NAME:?}" "${SQL_ADMIN_OBJECT_ID:?}" "${OPS_ALERT_EMAIL:?}"
for asset in api.zip functions.zip migrations.sql; do
  test -s "artifacts/cloud/$asset"
done

az group create --name "$AZURE_RESOURCE_GROUP" --location "$AZURE_LOCATION"   --tags workload=recon-platform --output none
result=$(az deployment group create   --resource-group "$AZURE_RESOURCE_GROUP" --name recon   --template-file infra/main.bicep --query properties.outputs --output json   --parameters apiClientId="$ENTRA_API_CLIENT_ID" spaClientId="$ENTRA_SPA_CLIENT_ID"   sqlAdminName="$SQL_ADMIN_NAME" sqlAdminObjectId="$SQL_ADMIN_OBJECT_ID" alertEmail="$OPS_ALERT_EMAIL")
output() { jq -er --arg key "$1" '.[$key].value' <<<"$result"; }
sql_server=$(output sqlName)
firewall_rule="migration-${GITHUB_RUN_ID:-manual}-${GITHUB_RUN_ATTEMPT:-1}"
address=$(curl -fsS https://api.ipify.org)
[[ "$address" =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]]
cleanup() {
  az sql server firewall-rule delete --resource-group "$AZURE_RESOURCE_GROUP"     --server "$sql_server" --name "$firewall_rule" --output none
}
az sql server firewall-rule create --resource-group "$AZURE_RESOURCE_GROUP" --server "$sql_server"   --name "$firewall_rule" --start-ip-address "$address" --end-ip-address "$address" --output none
trap cleanup EXIT
pwsh -NoLogo -NoProfile -File infra/migrate.ps1   -Server "$(output sqlFqdn)" -Database "$(output databaseName)"   -ApiClientId "$(output apiIdentityClientId)" -Migration artifacts/cloud/migrations.sql
cleanup
trap - EXIT

az webapp deploy --resource-group "$AZURE_RESOURCE_GROUP" --name "$(output apiName)"   --src-path artifacts/cloud/api.zip --type zip --output none
az functionapp deployment source config-zip --resource-group "$AZURE_RESOURCE_GROUP"   --name "$(output functionName)" --src artifacts/cloud/functions.zip --output none
az functionapp function list --resource-group "$AZURE_RESOURCE_GROUP"   --name "$(output functionName)" --query '[].name' --output tsv | grep -q '/InboxTrigger$'
url=$(output apiUrl)
curl -fSs --retry 12 --retry-delay 5 --retry-all-errors "$url/health"
auth_status=$(curl -sS --output /dev/null --write-out '%{http_code}' "$url/api/session")
[[ "$auth_status" == 401 ]]
printf '\nDeployed to %s\n' "$url"
