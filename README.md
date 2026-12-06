# Recon Desk

Recon Desk compares an internal book with a custodian or broker statement. It ingests CSV, fixed-width, JSON and simplified FIX files, normalizes them against effective-dated reference data, quarantines bad rows, and gives operations staff a queue to investigate differences. Adjustments require a second operator and every workflow action is recorded in SQL.

## Run locally

With Docker, Node 22 and the .NET 9 SDK available, start SQL Server, Azurite, the Service Bus emulator, the Functions host and the console from the repository root.

```bash
./scripts/local.sh
```

Open [Recon Desk](http://127.0.0.1:5080). The launcher installs project dependencies and a pinned Functions Core Tools build if needed. On Apple Silicon, turn on Rosetta for amd64 containers. The [local operations guide](docs/OPERATIONS.md) has the .NET installer and a separate Colima profile command.

In a second terminal, seed the synthetic books through the real inbox.

```bash
./scripts/seed-demo.py
```

1. In **Reconciliation**, refresh the runs and open trade **TR-2402**. The internal quantity is 250 and the custodian reports 225.
2. As Alex, assign the break, leave a comment, or choose **Propose adjustment**. Try approving it as Alex. The API rejects self-approval even though Alex has both roles.
3. Switch to Blair and approve the proposal. The break resolves and the audit trail identifies both operators.
4. Open **Daily summary**, download **Export CSV**, or visit **File inbox** to see the rejected row with the unknown security.

![The reconciliation console showing a quantity break and its pending adjustment](docs/images/reconciliation.png)

[See the file inbox and quarantine view](docs/images/quarantine.png).

Stop the API and Functions with Ctrl-C. Stop the containers with `docker compose down` from the same Docker context.

## Verify

```bash
dotnet test --logger 'console;verbosity=normal'
npm --prefix ui ci
npm --prefix ui run lint
npm --prefix ui run typecheck
(cd ui && PLAYWRIGHT_BROWSERS_PATH=../.local/playwright npx playwright install chromium)
./scripts/test-browser.sh
```

The xUnit suite starts a fresh SQL Server container, applies the EF migrations, and runs the million-row-per-side workload. The Playwright test drives the Angular console and the local Azure emulators. Both are in the [GitHub Actions workflow](.github/workflows/ci.yml).

Start the architecture review at [Design](docs/DESIGN.md), then use the [review guide](docs/REVIEW_GUIDE.md). [Results](docs/RESULTS.md) holds the measured workload and plan. [Operations](docs/OPERATIONS.md) covers troubleshooting and the Azure cost estimate. [Next steps](docs/NEXT_STEPS.md) gives the commands for the Azure work left unverified.

This project was built with AI coding agents. It was verified with executed xUnit and Playwright suites, the actual SQL Server query plan, and offline checks of the Azure build artifacts. Azure deployment requires a later, explicitly authorized run of the manual workflow.
