# Azure demo

## Package locally

Release packages target .NET 10. Local development uses .NET 9. [Functions runtime support](https://learn.microsoft.com/en-us/azure/azure-functions/functions-versions)

```bash
./scripts/install-dotnet.sh 10.0
export PATH="$HOME/.dotnet:$PATH"
mkdir -p .local
az bicep build --file infra/main.bicep --outfile .local/main.arm.json
./scripts/package-cloud.sh
unzip -l artifacts/cloud/api.zip
unzip -l artifacts/cloud/functions.zip
```

## Deploy

Use a dedicated resource group in a subscription approved for demo costs. Add required reviewers to the GitHub environment `azure-demo`. Pick a SQL administrator or group that gives the workflow principal migration access.

```bash
az login --tenant "$AZURE_TENANT_ID"
az account set --subscription "$AZURE_SUBSCRIPTION_ID"
RECON_REDIRECT_URI=https://localhost ./scripts/register-entra.sh
```

Set `ENTRA_API_CLIENT_ID` and `ENTRA_SPA_CLIENT_ID` from the script output. Grant SPA consent and assign each operator a role ID from [entra-api.json](../infra/entra-api.json).

```bash
az ad app permission admin-consent --id "$ENTRA_SPA_CLIENT_ID"
api_sp=$(az ad sp show --id "$ENTRA_API_CLIENT_ID" --query id -o tsv)
jq -n --arg principal "$OPERATOR_OBJECT_ID" --arg resource "$api_sp" --arg role "$RECON_ROLE_ID" \
  '{principalId:$principal, resourceId:$resource, appRoleId:$role}' > .local/entra/role.json
az rest --method POST --url "https://graph.microsoft.com/v1.0/servicePrincipals/$api_sp/appRoleAssignedTo" \
  --body @.local/entra/role.json --output none
```

Give the deployment principal resource-group access and federate it with the GitHub environment.

```bash
az group create -n "$AZURE_RESOURCE_GROUP" -l "$AZURE_LOCATION" --tags workload=recon-platform
group_scope=$(az group show -n "$AZURE_RESOURCE_GROUP" --query id -o tsv)
deployer_sp=$(az ad sp show --id "$AZURE_CLIENT_ID" --query id -o tsv)
az role assignment create --assignee-object-id "$deployer_sp" --assignee-principal-type ServicePrincipal \
  --role Contributor --scope "$group_scope"
az role assignment create --assignee-object-id "$deployer_sp" --assignee-principal-type ServicePrincipal \
  --role 'Role Based Access Control Administrator' --scope "$group_scope"
jq -n --arg repo "$GITHUB_REPOSITORY" \
  '{name:"recon-deployment",issuer:"https://token.actions.githubusercontent.com",
    subject:("repo:"+$repo+":environment:azure-demo"),audiences:["api://AzureADTokenExchange"]}' \
  > .local/entra/federation.json
az ad app federated-credential create --id "$AZURE_CLIENT_ID" --parameters .local/entra/federation.json
```

Set the GitHub environment variables.

- `AZURE_SUBSCRIPTION_ID`, `AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, `AZURE_RESOURCE_GROUP`, `AZURE_LOCATION`
- `ENTRA_API_CLIENT_ID`, `ENTRA_SPA_CLIENT_ID`, `SQL_ADMIN_OBJECT_ID`, `SQL_ADMIN_NAME`, `OPS_ALERT_EMAIL`

```bash
gh workflow run azure.yml --ref main
gh run list --workflow azure.yml --limit 1
```

Set `RUN_ID` to the ID of your dispatch. Watch the run, then set the SPA redirect to the deployed URL.

```bash
gh run watch "$RUN_ID" --exit-status
RECON_URL=$(az deployment group show -g "$AZURE_RESOURCE_GROUP" -n recon \
  --query properties.outputs.apiUrl.value -o tsv)
spa_object=$(az ad app show --id "$ENTRA_SPA_CLIENT_ID" --query id -o tsv)
jq -n --arg uri "$RECON_URL" '{spa:{redirectUris:[$uri]}}' > .local/entra/spa-redirect.json
az rest --method PATCH --url "https://graph.microsoft.com/v1.0/applications/$spa_object" \
  --body @.local/entra/spa-redirect.json --output none
curl -fsS "$RECON_URL/health"
```

## Check the deployment

Sign in as Admin, Analyst and Approver. Add source aliases, upload two synthetic books and have a second user approve an adjustment. The baseline uses public endpoints. Set up private connectivity and access and retention rules before importing sensitive data.

As a Blob Data Contributor, upload an invalid envelope. Check the Function log and ingestion alert email.

```bash
storage=$(az deployment group show -g "$AZURE_RESOURCE_GROUP" -n recon \
  --query properties.outputs.storageName.value -o tsv)
printf 'synthetic failure only\n' > .local/alert-test.txt
az storage blob upload --account-name "$storage" --container-name inbox --name alert-test.txt \
  --file .local/alert-test.txt --auth-mode login
```

As a Service Bus Data Sender, send a notice without a subject. Check the dead-letter metric, alert email and Reconciliation operations workbook.

```bash
bus=$(az deployment group show -g "$AZURE_RESOURCE_GROUP" -n recon \
  --query properties.outputs.busName.value -o tsv)
az rest --method POST --resource https://servicebus.azure.net \
  --url "https://$bus.servicebus.windows.net/ingestion/messages" \
  --headers Content-Type=text/plain --body 'synthetic alert check'
bus_id=$(az servicebus namespace show -g "$AZURE_RESOURCE_GROUP" -n "$bus" --query id -o tsv)
az monitor metrics list --resource "$bus_id" --metric DeadletteredMessages \
  --filter "EntityName eq 'ingestion'" --aggregation Maximum --interval PT1M
```

## Repeat the benchmark

On a native amd64 Docker host, capture the SQL Server plan with the benchmark test.

```bash
RECON_BENCHMARK_PLAN="$PWD/artifacts/plans" dotnet test --filter Category=Benchmark \
  --logger 'console;verbosity=detailed'
```

For Azure SQL, use a disposable, migrated database. Run the seed as the SQL administrator from an allowed client IP.

```bash
export RECON_SQL_SERVER=$(az deployment group show -g "$AZURE_RESOURCE_GROUP" -n recon \
  --query properties.outputs.sqlFqdn.value -o tsv)
pwsh -NoProfile -Command '
  Import-Module SqlServer
  $token = az account get-access-token --resource https://database.windows.net/ --query accessToken -o tsv
  if ($LASTEXITCODE -ne 0 -or -not $token) { throw "Could not acquire SQL token" }
  Invoke-Sqlcmd -ServerInstance $env:RECON_SQL_SERVER -Database Recon -AccessToken $token `
    -AbortOnError -QueryTimeout 900 -InputFile tests/Recon.Tests/BenchmarkSeed.sql
'
```

In the console, compare 2025-12-31 with default keys and zero tolerances. Check the counts against [Results](RESULTS.md) and read the request duration once telemetry arrives.

```bash
insights=$(az deployment group show -g "$AZURE_RESOURCE_GROUP" -n recon \
  --query properties.outputs.insightsName.value -o tsv)
az monitor app-insights query --app "$insights" --resource-group "$AZURE_RESOURCE_GROUP" \
  --analytics-query 'requests | where url endswith "/api/runs" and name startswith "POST" | project timestamp, duration, success | order by timestamp desc'
```

## Tear down a deployed demo

Export any data you need first. The script deletes the tagged resource group. Remove demo-only Entra registrations and federation separately.

```bash
./scripts/teardown-azure.sh --delete "$AZURE_RESOURCE_GROUP"
az group exists --name "$AZURE_RESOURCE_GROUP"
```

```bash
az ad app delete --id "$ENTRA_SPA_CLIENT_ID"
az ad app delete --id "$ENTRA_API_CLIENT_ID"
az ad app federated-credential delete --id "$AZURE_CLIENT_ID" --federated-credential-id recon-deployment
```
