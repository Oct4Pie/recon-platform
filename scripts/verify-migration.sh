#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
test -s artifacts/cloud/migrations.sql
# Run only against the loopback demo Compose SQL service.
sqlcmd() {
  docker compose exec -T sql /opt/mssql-tools18/bin/sqlcmd -b -C -S localhost     -U sa -P 'LocalRecon!Dev2026' "$@"
}
db="ReconReleaseCheck_$$"
sqlcmd -Q "CREATE DATABASE [$db];"
trap 'sqlcmd -Q "DROP DATABASE [$db];"' EXIT
sqlcmd -d "$db" -i /dev/stdin < artifacts/cloud/migrations.sql
sqlcmd -d "$db" -i /dev/stdin < artifacts/cloud/migrations.sql
sqlcmd -d "$db" -Q "
  IF (SELECT COUNT(*) FROM dbo.__EFMigrationsHistory) <> 1
    THROW 51004, 'Expected one applied migration.', 1;
  IF OBJECT_ID('dbo.TR_Audit_AppendOnly', 'TR') IS NULL
    THROW 51005, 'Expected audit trigger.', 1;
"
