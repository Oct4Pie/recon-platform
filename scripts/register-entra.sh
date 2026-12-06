#!/usr/bin/env bash
# Run once in the target tenant before the first Azure deployment.
set -euo pipefail
cd "$(dirname "$0")/.."
: "${RECON_REDIRECT_URI:?Set this to the HTTPS API app origin from docs/NEXT_STEPS.md.}"
[[ "$RECON_REDIRECT_URI" =~ ^https://[a-zA-Z0-9.-]+$ ]]
mkdir -p .local/entra
api=$(az ad app create --display-name 'Recon Desk API' --sign-in-audience AzureADMyOrg   --query '{app:appId,object:id}' --output json)
api_id=$(jq -er .app <<<"$api")
api_object=$(jq -er .object <<<"$api")
scope_id='0c4cdb2c-32a3-460f-8fc7-d526f1fa3b4c'
jq --arg uri "api://$api_id" --arg scope "$scope_id" '.identifierUris = [$uri] | .api.oauth2PermissionScopes[0].id = $scope'   infra/entra-api.json > .local/entra/api.json
az rest --method PATCH --url "https://graph.microsoft.com/v1.0/applications/$api_object"   --body @.local/entra/api.json --output none
az ad sp create --id "$api_id" --output none

spa=$(az ad app create --display-name 'Recon Desk Console' --sign-in-audience AzureADMyOrg   --query '{app:appId,object:id}' --output json)
spa_id=$(jq -er .app <<<"$spa")
spa_object=$(jq -er .object <<<"$spa")
jq -n --arg uri "$RECON_REDIRECT_URI" --arg api "$api_id" --arg scope "$scope_id"   '{spa:{redirectUris:[$uri]},requiredResourceAccess:[{resourceAppId:$api,resourceAccess:[{id:$scope,type:"Scope"}]}]}'   > .local/entra/spa.json
az rest --method PATCH --url "https://graph.microsoft.com/v1.0/applications/$spa_object"   --body @.local/entra/spa.json --output none
az ad sp create --id "$spa_id" --output none
printf 'ENTRA_API_CLIENT_ID=%s\nENTRA_SPA_CLIENT_ID=%s\n' "$api_id" "$spa_id"
