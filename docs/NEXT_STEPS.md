# Work left to verify

Azure deployment, real Entra sign-in, Azure SQL throughput, and Azure Monitor alert delivery are **not yet measured**. The repository's deployment workflow is manual. The steps below require explicit authorization for the target Azure subscription and the creation of billable resources.

## Package and inspect without Azure

```bash
./scripts/install-dotnet.sh 10.0
export PATH="$HOME/.dotnet:$PATH"
mkdir -p .local
az bicep build --file infra/main.bicep --outfile .local/main.arm.json
./scripts/package-cloud.sh
unzip -l artifacts/cloud/api.zip
unzip -l artifacts/cloud/functions.zip
```

The checked-in .NET 9 development target stays available. The release package targets .NET 10 because Azure Functions .NET 9 is out of support. [Azure Functions notice](https://learn.microsoft.com/en-us/azure/azure-functions/functions-versions)

## Deploy from GitHub Actions after approval

Use a dedicated demo resource group in a subscription approved to incur cost. In the authorized repository, configure environment `azure-demo` with required reviewers. Choose a tenant admin or group for Azure SQL that grants the workflow principal migration rights. Then register the API and SPA in that tenant. A placeholder redirect lets you create the registrations before App Service returns its hostname.

```bash
az login --tenant "$AZURE_TENANT_ID"
az account set --subscription "$AZURE_SUBSCRIPTION_ID"
RECON_REDIRECT_URI=https://localhost ./scripts/register-entra.sh
```

Use the printed IDs as `ENTRA_API_CLIENT_ID` and `ENTRA_SPA_CLIENT_ID`. Grant consent for the SPA and assign app roles in the API enterprise application. For each user, set the object ID and choose the matching role ID from `infra/entra-api.json`.

```bash
az ad app permission admin-consent --id "$ENTRA_SPA_CLIENT_ID"
api_sp=$(az ad sp show --id "$ENTRA_API_CLIENT_ID" --query id -o tsv)
jq -n --arg principal "$OPERATOR_OBJECT_ID" --arg resource "$api_sp" --arg role "$RECON_ROLE_ID" \
  '{principalId:$principal, resourceId:$resource, appRoleId:$role}' > .local/entra/role.json
az rest --method POST --url "https://graph.microsoft.com/v1.0/servicePrincipals/$api_sp/appRoleAssignedTo" \
  --body @.local/entra/role.json --output none
```

Use an Entra deployment application with a federated credential matching environment `azure-demo`. The workflow principal needs Contributor and Role Based Access Control Administrator on the deployment resource group and the Azure SQL administrator access described above. An authorized subscription administrator can prepare the resource group and federation:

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

Set these GitHub environment variables using the tenant and resource group you approved:

- `AZURE_SUBSCRIPTION_ID`, `AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, `AZURE_RESOURCE_GROUP`, `AZURE_LOCATION`
- `ENTRA_API_CLIENT_ID`, `ENTRA_SPA_CLIENT_ID`, `SQL_ADMIN_OBJECT_ID`, `SQL_ADMIN_NAME`, `OPS_ALERT_EMAIL`

```bash
gh workflow run azure.yml --ref main
gh run list --workflow azure.yml --limit 1
gh run watch <run-id> --exit-status
RECON_URL=$(az deployment group show -g "$AZURE_RESOURCE_GROUP" -n recon \
  --query properties.outputs.apiUrl.value -o tsv)
spa_object=$(az ad app show --id "$ENTRA_SPA_CLIENT_ID" --query id -o tsv)
jq -n --arg uri "$RECON_URL" '{spa:{redirectUris:[$uri]}}' > .local/entra/spa-redirect.json
az rest --method PATCH --url "https://graph.microsoft.com/v1.0/applications/$spa_object" \
  --body @.local/entra/spa-redirect.json --output none
curl -fsS "$RECON_URL/health"
```

Sign in to the deployment as an Admin, an Analyst and an Approver. Add two source aliases, upload two synthetic books, and approve an adjustment with the second user. To verify failure alerts, an authorized Blob Data Contributor can upload a malformed envelope directly to the demo storage account:

```bash
storage=$(az deployment group show -g "$AZURE_RESOURCE_GROUP" -n recon \
  --query properties.outputs.storageName.value -o tsv)
printf 'synthetic failure only\n' > .local/alert-test.txt
az storage blob upload --account-name "$storage" --container-name inbox --name alert-test.txt \
  --file .local/alert-test.txt --auth-mode login
```

Wait for the Function log and the configured alert email. To verify the broker alert, run this as an authorized Service Bus Data Sender in the same dedicated demo. The worker dead-letters the synthetic notice because it has no supported subject. [Microsoft Service Bus REST send](https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-rest-send-entra-token-how-to)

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

Confirm the configured alert email and workbook in the target subscription. The baseline uses public service endpoints. Use private connectivity and set access and retention rules before importing sensitive records.

## Repeat the workload on native Linux

Native amd64 and Azure SQL performance have not yet been measured. On a native amd64 Docker host, run:

```bash
RECON_BENCHMARK_PLAN="$PWD/artifacts/plans" dotnet test --filter Category=Benchmark \
  --logger 'console;verbosity=detailed'
```

For Azure SQL, use a separate authorized deployment whose database can be discarded. The migration must already be applied. Run the seed as the Azure SQL administrator from an allowed client IP:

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

In the deployed console, run comparison for **2025-12-31** with default keys and zero tolerances. Compare the results to the counts in [Results](RESULTS.md). Query the request duration after telemetry arrives:

```bash
insights=$(az deployment group show -g "$AZURE_RESOURCE_GROUP" -n recon \
  --query properties.outputs.insightsName.value -o tsv)
az monitor app-insights query --app "$insights" --resource-group "$AZURE_RESOURCE_GROUP" \
  --analytics-query 'requests | where url endswith "/api/runs" and name startswith "POST" | project timestamp, duration, success | order by timestamp desc'
```

The local benchmark and the S0 cost estimate don't predict the time on that tier.

## Tear down a deployed demo

Export any data you want to retain. This command deletes the tagged Azure resource group.

```bash
./scripts/teardown-azure.sh --delete "$AZURE_RESOURCE_GROUP"
az group exists --name "$AZURE_RESOURCE_GROUP"
```

If the API and SPA registrations were created only for this demo, remove them as a separate Entra admin action. Remove the deployment application's federation if it was scoped only to this environment.

```bash
az ad app delete --id "$ENTRA_SPA_CLIENT_ID"
az ad app delete --id "$ENTRA_API_CLIENT_ID"
az ad app federated-credential delete --id "$AZURE_CLIENT_ID" --federated-credential-id recon-deployment
```
