param(
    [Parameter(Mandatory)][string]$Server,
    [Parameter(Mandatory)][string]$Database,
    [Parameter(Mandatory)][guid]$ApiClientId,
    [Parameter(Mandatory)][string]$Migration
)

$ErrorActionPreference = 'Stop'
Import-Module SqlServer
$token = az account get-access-token --resource 'https://database.windows.net/' --query accessToken --output tsv
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($token)) { throw 'Unable to obtain an Azure SQL access token' }
$sqlOptions = @{
    ServerInstance = $Server
    Database = $Database
    AccessToken = $token
    AbortOnError = $true
    QueryTimeout = 300
    ConnectionTimeout = 15
}
# Firewall rules can take time to become effective. Retry connectivity before running DDL.
for ($attempt = 1; $attempt -le 12; $attempt++) {
    try {
        Invoke-Sqlcmd @sqlOptions -Query 'SELECT 1;' | Out-Null
        break
    } catch {
        if ($attempt -eq 12) { throw }
        Start-Sleep -Seconds 5
    }
}
Invoke-Sqlcmd @sqlOptions -InputFile $Migration
# Azure SQL encodes the managed identity application/client GUID as a binary SID.
$sid = '0x' + [Convert]::ToHexString($ApiClientId.ToByteArray())
$query = @"
IF DATABASE_PRINCIPAL_ID(N'recon_runtime') IS NULL
    CREATE ROLE recon_runtime;
IF EXISTS (SELECT 1 FROM sys.database_principals WHERE name=N'recon_api' AND sid<>$sid)
    THROW 51002, 'The provisioned API identity changed. Review the existing database user.', 1;
IF DATABASE_PRINCIPAL_ID(N'recon_api') IS NULL
    CREATE USER recon_api WITH SID = $sid, TYPE = E;
IF ISNULL(IS_ROLEMEMBER(N'recon_runtime', N'recon_api'), 0) = 0
    ALTER ROLE recon_runtime ADD MEMBER recon_api;
GRANT SELECT, INSERT ON dbo.Receipts TO recon_runtime;
GRANT SELECT, INSERT ON dbo.Records TO recon_runtime;
GRANT SELECT, INSERT ON dbo.Quarantine TO recon_runtime;
GRANT SELECT, INSERT ON dbo.Aliases TO recon_runtime;
GRANT SELECT, INSERT, UPDATE ON dbo.Runs TO recon_runtime;
GRANT SELECT, INSERT, UPDATE ON dbo.Breaks TO recon_runtime;
GRANT SELECT, INSERT ON dbo.Audit TO recon_runtime;
GRANT UPDATE (Accepted, Rejected) ON dbo.Receipts TO recon_runtime;
DENY UPDATE, DELETE ON dbo.Audit TO recon_runtime;
"@
Invoke-Sqlcmd @sqlOptions -Query $query
