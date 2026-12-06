# Operations

## Local setup

Requires Docker Compose v2, Node 22, npm, Python 3, curl, unzip, rsync, shasum and .NET 9. The launcher downloads missing Functions Core Tools.

```bash
./scripts/install-dotnet.sh
```

Add `$HOME/.dotnet` to PATH for direct SDK use. On Apple Silicon, set up Colima with Rosetta for both amd64 images:

```bash
colima start recon-platform --vm-type vz --vz-rosetta --cpu 8 --memory 24 --disk 35 --activate=false
colima stop recon-platform
./scripts/local.sh
```

Select another engine with `DOCKER_CONTEXT` or `DOCKER_HOST`. The launcher uses disposable Compose projects and loopback ports. It stops profiles it started once containers are gone.

## File formats

UTF-8, up to 8 MiB. Direct inbox blobs use flat names prefixed `internal-` or `external-`. Account and security need effective aliases.

- CSV uses `kind,id,account,security,date,quantity,price,settlement` as its header. No multiline fields.
- Fixed-width (`.fw`) widths `1,16,12,16,10,16,16,10`, with space padding and T or P for kind.
- JSON uses an object array with lowercase keys and numeric or string amounts.
- FIX accepts one fill execution report per line, delimited by pipe or SOH. Use `35=8`, `150=F`, plus tags `17` execution ID, `1` account, `48` security, `75` business date, `32` last quantity, `31` last price and `64` settlement date.

Trade IDs apply to trades only. Dates use YYYY-MM-DD or YYYYMMDD. Signed amounts have up to six fractional digits. Rejections use one-based row numbers, or 0 for file errors. SQL keeps full rows. Previews cap at 4,096 characters.

## Troubleshooting

- For a missing receipt, check `.local/logs/functions.log` and then `.local/logs/api.log`. For the broker, run `docker --context colima-recon-platform compose -p "$RECON_COMPOSE_PROJECT" logs --tail=80 bus` using the project shown at startup.
- Check the Functions poison queue for bad envelopes and the Service Bus dead-letter queue for invalid notices or digests. For committed receipts, upload only the corrected rows.
- The scheduler checks each minute for one run per slot, comparing the previous UTC date at 06:00 UTC by default. Set `Schedule__UtcHour` and `Schedule__Rules__*` to change it. Run missed dates and late files on demand.

## Azure cost estimate

West US 2 retail rates, December 5, 2026. USD, 730 compute hours, 30 database days, 1 GB hot LRS and 1 GB logs. [Azure Retail Prices API](https://learn.microsoft.com/en-us/rest/api/cost-management/retail-prices/azure-retail-prices)

| Meter | Monthly estimate |
|---|---:|
| Shared Linux S1 plan, 730 × $0.08 | $58.40 |
| SQL S0, 30 × $0.4839 | $14.52 |
| Standard Service Bus, light traffic | $10.00 |
| 5-minute log alert and one metric time series | $1.60 |
| Blob storage and 10,000 reads and writes each | $0.08 |
| Key Vault, up to 10,000 standard operations | $0.03 |
| Logs before any free grant, 1 × $2.30 | $2.30 |
| Total | $86.93 |

Allow for runners, identity licensing, egress, extra telemetry, taxes, backups and quotas. S0 is for demos. Size Azure SQL from measured load. [Deployment and teardown](AZURE.md)
