# Recon Desk

Recon Desk helps investment operations teams compare internal trades and positions with custodian or broker statements. It quarantines invalid rows, identifies breaks, and records how operators resolve them, with a second person required to approve adjustments.

![Recon Desk shows trade TR-2402 with 250 units internally, 225 at the custodian, and a pending adjustment.](docs/media/reconciliation.png)

[See the file inbox and quarantine view](docs/media/quarantine.png).

## Run it

With Docker Compose, Node 22, Python 3 and the .NET 9 SDK installed, run:

```bash
./scripts/local.sh
```

Open the printed URL, then select **TR-2402** to work a seeded quantity break. Propose an adjustment as Alex, switch to Blair, and approve it to see both operators in the audit trail. Ctrl-C shuts down the demo and removes its disposable data. On Apple Silicon, use a Rosetta-enabled Docker engine. [Setup and troubleshooting](docs/OPERATIONS.md#local-dependencies)

## Test it

```bash
./scripts/test.sh
```

CI uses this same command. It runs xUnit against real SQL Server and Playwright against Angular, ASP.NET Core, the Blob-triggered Function, Azurite and the Service Bus emulator. [Review guide](docs/REVIEW_GUIDE.md)

## Architecture and results

The Function sends a blob pointer and SHA-256 digest through Service Bus. A background worker commits the receipt, trades, positions and quarantine rows together. A set-based SQL comparison finds the breaks, and the Angular console handles workflow and reporting. [Design](docs/DESIGN.md)

On an 18-core Apple Silicon Mac, the SQL Server benchmark compared **1 million trades per side** in a 2.80 s median on the final run and returned **999,000 matches and 1,000 quantity breaks**. [Timings, indexes and actual query plan](docs/RESULTS.md)

## How this was built

I built this project with AI coding agents and verified it with a code review, automated tests, fresh-clone runs, dependency audits and SQL Server measurements. The Azure release artifacts were built and checked locally. [Azure deployment and live verification](docs/NEXT_STEPS.md)
