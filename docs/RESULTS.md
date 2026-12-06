# Local verification results

Measured December 5, 2026, on a Mac17,7 with 18 CPU cores and 128 GiB RAM. The amd64 SQL Server Developer 2022 container ran through Rosetta in a Colima profile configured with 8 vCPUs and 24 GiB of RAM. SQL Server reported build 16.0.4315.2. The local build used .NET SDK 9.0.321, runtime 9.0.23, and Node 22.18.0.

## Test suite

| Suite | Second pass | Third pass |
|---|---:|---:|
| xUnit, including SQL Server integrations and the benchmark | 43 passed | 46 passed |
| Playwright, against Angular and the Azure emulators | 2 passed | 2 passed |
| **Total** | **45 passed** | **48 passed** |

Both third-pass verification runs used temporary Git clones with no manually set launch variables. The demo downloaded Functions Core Tools, seeded all four feed formats, and produced the [README screenshots](../README.md). The test runner downloaded Chromium and ran the .NET and browser suites. See the [review guide](REVIEW_GUIDE.md#tests) for what they cover.

## Reconciliation benchmark

The fixture inserts 1,000,000 normalized trades per side for one business date. All keys exist on both sides. The external feed differs by one unit on every 1,000th trade. With default keys and zero tolerances, each run returned 999,000 matches and 1,000 quantity breaks.

| Comparison | First clone | Final clone |
|---|---:|---:|
| First after seeding | 5,851.0 ms | 3,766.1 ms |
| Repeat 1 | 3,476.7 ms | 2,804.7 ms |
| Repeat 2 | 4,683.7 ms | 2,221.2 ms |
| **Median of three** | **4,683.7 ms** | **2,804.7 ms** |

Timing starts at `Reconciliation.RunAsync` and includes the SQL transaction, break writes and run audit. It excludes container startup, fixture inserts and plan capture. The inserts can warm SQL Server's buffers. Other work shared the machine during verification. This fixture has sparse breaks and no duplicate keys.

### Actual SQL plan

A separate instrumented execution of [Matching.sql](../src/Recon.Core/Matching.sql) used two covering seeks on `IX_Records_Match`, each reading 1,000,000 rows. The index starts with business date and side, then record kind, trade ID, account and security. It includes quantity, price and settlement. SQL Server streamed both groups into a full outer merge join at degree of parallelism 8. The optimizer estimated about 1.50 million joined rows and produced 1.00 million. The join and temp table write took 7,727 ms in that capture and used a 12,424 KB memory grant. The captured statement had no spill warning. The remaining statements wrote 1,000 breaks and computed the run totals from the temp table.

To reproduce the workload and save actual SQL Server Showplan XML:

```bash
RECON_BENCHMARK_PLAN="$PWD/artifacts/plans" ./scripts/test.sh
```

Read the three comparison times in the benchmark result in `.local/logs/recon.trx`. See [Operations](OPERATIONS.md#local-dependencies) for the engine requirements.

## Other checks

| Check | Observed result |
|---|---|
| Seeded demo through the four feed adapters | 6 accepted records per side, 1 quarantined row, 2 matched keys and 6 breaks. |
| Azure release artifacts | Bicep 0.49.2 lint and compile passed offline. The .NET 10 API and Functions ZIPs built. Running the generated migration script twice against one disposable SQL Server database left 1 migration record and the audit trigger. The packaged API served the site in Production and returned HTTP 401 with a demo identity. |
| Dependency audits | No advisories in the .NET 9 or .NET 10 NuGet graphs, and 0 in npm production dependencies. npm reported 4 moderate entries in unused Karma build tooling. |
| CI workflow syntax | `actionlint` passed. CI uses `./scripts/test.sh`. |

Azure deployment, live Entra sign-in, native amd64 throughput, Azure SQL throughput and cloud alert delivery remain open. [Live verification commands](NEXT_STEPS.md)
