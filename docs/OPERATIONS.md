# Operations

## Local dependencies

Use Docker with amd64 support, Node.js 22, npm, Python 3, curl, unzip, rsync and the .NET 9 SDK. The one-command launcher installs the npm dependencies and downloads Functions Core Tools if it can't find `func`. Install .NET in your user directory with:

```bash
./scripts/install-dotnet.sh
export PATH="$HOME/.dotnet:$PATH"
```

For Apple Silicon, an isolated Colima instance with Rosetta can run the SQL Server and Service Bus x64 images. SQL Server in emulation is suitable for this demo and Microsoft supports native x64 Linux for production. [SQL Server containers](https://learn.microsoft.com/en-us/sql/linux/install-upgrade/quickstart-install-docker) · [Microsoft's Rosetta walkthrough](https://devblogs.microsoft.com/azure-sql/development-with-sql-in-containers-on-macos/)

```bash
colima start recon-platform --vm-type vz --vz-rosetta --cpu 8 --memory 24 --disk 35 --activate=false --mount "$PWD:w"
export DOCKER_CONTEXT=colima-recon-platform
./scripts/local.sh
```

For Testcontainers with this profile, point it at the same engine. The empty Docker config lets tests pull public images without consulting personal registry credentials.

```bash
mkdir -p .local/docker
printf '{}\n' > .local/docker/config.json
DOCKER_CONFIG="$PWD/.local/docker" \
  DOCKER_HOST="unix://$HOME/.colima/recon-platform/docker.sock" \
  TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE=/var/run/docker.sock \
  dotnet test --logger 'console;verbosity=normal'
```

The emulator defaults in `scripts/local-env.sh` are public local-only values. Compose publishes SQL Server, Azurite and Service Bus on loopback. Files and SQL rows persist across restarts. `docker compose down` stops the containers and preserves volumes. Add `--volumes` only to deliberately delete the demo data. Stop the isolated profile with `colima stop recon-platform`.

## File contracts

All input uses UTF-8 and a maximum of 8 MiB. Direct blobs use flat names starting with `internal-` or `external-` and the extension below. The upload endpoint populates the same inbox with unique names. An alias must be in effect on the business date for both the source account and security. Valid formats are:

| Format | Layout |
|---|---|
| `.csv` | Header `kind,id,account,security,date,quantity,price,settlement`. CSV quoting is accepted within a physical line. |
| `.fw` | The same fields in widths `1,16,12,16,10,16,16,10`. Use `T` or `P` for kind and pad fields with spaces. |
| `.json` | Array of objects with the same lowercase property names. Amounts may be JSON numbers or decimal strings. |
| `.fix` | One fill execution report per line, using pipe or SOH as the separator, with `35=8`, `150=F`, `17` execution ID, `1` account, `48` security, `75` business date, `32` last quantity, `31` last price, and `64` settlement date. |

Trade IDs are required for trades. A position's ID is ignored. Business and settlement dates accept `YYYY-MM-DD` or `YYYYMMDD`. Quantity and price allow signed decimal values with up to six fractional digits. Bad logical records record their original line or JSON array index, counted from one. A file-level parse error uses row zero.

## Inspect trouble

- For a missing receipt, check `.local/logs/functions.log` first. A successful trigger logs that it queued a blob. Then inspect `.local/logs/api.log` for delivery, SQL errors or quarantine. Also check `docker compose ps` and `docker compose logs --tail=80 bus`.
- An invalid envelope fails in the Function and eventually goes to its storage poison queue. A mismatched digest or malformed notice goes to the Service Bus dead-letter subqueue. Review the reason before sending a corrected notice or new file. The worker's lock renewals protect ongoing work, and exhausted retries are surfaced by the DLQ alert.
- A receipt with rejected rows is a committed import. Use **File inbox** to inspect the rejected rows. Fix the feed or reference data and submit only corrected records as a new file to avoid adding duplicates from previously accepted rows.
- In Azure, open the **Reconciliation operations** workbook under Application Insights. The ingestion error alert looks at traces. The Service Bus alert watches the `ingestion` queue's dead-letter metric. Verify both alerts in the target subscription before relying on the email path.
- The schedule defaults to 06:00 UTC and compares the preceding UTC date. Set `Schedule__UtcHour` and the `Schedule__Rules__*` environment variables to change that. It checks each minute. Use on-demand comparisons for late deliveries or missed dates.

## Estimated Azure monthly cost

West US 2 public retail rates checked December 5, 2026. USD, 730 compute hours, 30 database days, one Linux S1 instance shared by both apps, one Standard S0 database, one Standard Service Bus namespace, 1 GB hot LRS blobs, 1 GB of ingested logs and light operations. [Azure Retail Prices API](https://learn.microsoft.com/en-us/rest/api/cost-management/retail-prices/azure-retail-prices)

| Meter | Estimate per month |
|---|---:|
| Linux App Service S1, 730 × $0.08 | $58.40 |
| Azure SQL S0, 30 × $0.4839 | $14.52 |
| Service Bus Standard base, light traffic | $10.00 |
| 5-minute log alert and one metric time series | $1.60 |
| Blob capacity and 10,000 writes and reads each | $0.08 |
| Key Vault, up to 10,000 standard operations | $0.03 |
| Log ingestion before any free grant, 1 × $2.30 | $2.30 |
| **Estimated total** | **$86.93** |

This is a planning estimate. Runner costs, identity licensing, outbound data, extra log/metric dimensions, taxes, backup growth and regional quotas can change the bill. S0 is a low-throughput demo tier. Use measured Azure SQL load to choose a tier for the million-row workload. The [teardown command](NEXT_STEPS.md#tear-down-a-deployed-demo) deletes the tagged resource group.
