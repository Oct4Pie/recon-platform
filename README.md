# Recon Desk

Recon Desk compares an investment firm's trades and positions with its broker or custodian statements. It puts differences in a work queue and requires a second operator to approve an adjustment.

A spreadsheet join can spot a quantity difference. The harder part is telling a missing trade from a bad input row and keeping a record of who decided what. Recon Desk keeps the original rejected rows and gives each comparison its own breaks and audit history. [Design](docs/DESIGN.md)

![Trade TR-2402 shows 250 units internally, 225 at the custodian and a pending adjustment.](docs/media/reconciliation.png)

[File inbox and quarantine screenshot](docs/media/quarantine.png)

## Quick start

Install Docker Compose, Node 22, Python 3 and the .NET 9 SDK. Apple Silicon needs a Rosetta-enabled Docker engine. [Install steps](docs/OPERATIONS.md#local-setup)

```bash
./scripts/local.sh
```

Open the printed URL and select `TR-2402`. Propose an adjustment as Alex, switch to Blair and approve it. Press Ctrl-C to stop the demo and remove its data.

Run the same checks as CI with `./scripts/test.sh`. The suite uses SQL Server and runs the browser against the API, Blob trigger, Azurite and the Service Bus emulator.

## Comparison

The default trade key is trade ID, account and security. A position uses account and security. SQL groups each side, then joins the groups to find missing records, duplicate keys and differences outside the selected tolerances. A new run leaves earlier decisions and exports available.

## Results

On Apple Silicon with SQL Server under Rosetta, the final clone compared 1 million trades per side in a 2.80 s median, with 999,000 matches and 1,000 quantity breaks. [Timings and query plan](docs/RESULTS.md)

## Build notes

I built this with AI coding agents and checked the ingestion, comparison and approval flow with SQL Server and browser tests. I built and checked the Azure packages locally. The first live deployment is still open. [Azure runbook](docs/AZURE.md) · [Roadmap](docs/ROADMAP.md)

## License

This repository has no license file.
