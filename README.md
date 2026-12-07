# Recon Desk

Recon Desk compares an investment firm's trades and positions with its broker or custodian statements. Differences go into a work queue. A second operator must approve an adjustment.

![Trade TR-2402 shows 250 units internally, 225 at the custodian and a pending adjustment.](docs/media/reconciliation.png)

## Quick start

Install Docker Compose, Node 22, Python 3 and the .NET 9 SDK. Apple Silicon needs a Rosetta-enabled Docker engine. [Install steps](docs/OPERATIONS.md#local-setup)

```bash
./scripts/local.sh
```

Open `TR-2402`, propose an adjustment as Alex, then approve it as Blair. The local SQL Server benchmark compared 1 million trades per side in a 2.80 s median. [Timings and query plan](docs/RESULTS.md)

[Design](docs/DESIGN.md) · [Azure runbook](docs/AZURE.md) · [MIT](LICENSE)

I used AI coding tools. `./scripts/test.sh` runs the SQL Server and browser tests for file ingestion through adjustment approval.
