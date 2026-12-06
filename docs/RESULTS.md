# Local verification results

Measured December 5, 2026, on a Mac17,7 with 18 CPU cores and 128 GiB RAM. SQL Server ran in an amd64 Docker container via Rosetta on Colima with 8 vCPUs and 24 GiB configured memory. SQL Server Developer 2022 reported build 16.0.4315.2. The host used .NET SDK 9.0.321 and runtime 9.0.23.

## Test suite

I reran the original suite and the expanded suite on the Mac and Colima profile above. The final command was `./scripts/test.sh` from a clean checkout. Node 22.18.0 ran the Angular and Playwright checks.

| Suite | Before | After |
|---|---:|---:|
| xUnit, including Docker integrations and the benchmark | 14 passed | 43 passed |
| Playwright against the console and local Azure emulators | 1 passed | 2 passed |
| **Total** | **15 passed** | **45 passed** |

The expanded suite confirmed the million-row-per-side workload still yields 999,000 matches and 1,000 breaks. The timings below are from the first pass. See the [test guide](REVIEW_GUIDE.md#tests) for the behavior covered by each suite and the remaining gaps.

## First-pass reconciliation benchmark

The fixture inserted 1,000,000 normalized trades per side for one business date. Every composite key was present on both sides. The external feed differed by one unit on every 1,000th trade. With default keys and zero tolerances, each comparison produced 999,000 matches and 1,000 quantity breaks.

| Comparison | Wall time |
|---|---:|
| First after seeding | 1,942.5 ms |
| Repeat 1 | 1,537.5 ms |
| Repeat 2 | 1,533.9 ms |
| **Median of three** | **1,537.5 ms** |

Timing starts at the call to `Reconciliation.RunAsync` and includes the SQL transaction, break writes and run audit. It excludes test container startup, fixture inserts and the separate actual-plan capture. The insert can warm buffers before the first comparison. An earlier three-run measurement on the same machine while the browser suite was running ranged from 3,000.5 ms to 4,959.9 ms. This workload has sparse breaks and no duplicate keys.

### Actual SQL plan

[Matching.sql](../src/Recon.Core/Matching.sql) performed two covering seeks on `IX_Records_Match`, each reading 1,000,000 rows. The index starts with business date and side, then record kind, trade ID, account and security, with quantity, price and settlement included. The engine streamed the side groups into a full outer merge join with degree of parallelism 8. The optimizer estimated about 1.50 million joined rows and produced 1.00 million. The join and temp table write took 1,550 ms in the instrumented execution. Its memory grant was 12,424 KB, and the captured plan showed no spill warning. The subsequent writes and summary statements used the temp table, persisting 1,000 breaks and returning the run totals.

To reproduce the measurements and save the three actual plans as SQL Server Showplan XML:

```bash
RECON_BENCHMARK_PLAN="$PWD/artifacts/plans" \
  dotnet test --filter Category=Benchmark --logger 'console;verbosity=detailed'
```

Use the Docker socket settings in [Operations](OPERATIONS.md#local-dependencies) if running through Colima.

## Other first-pass checks

| Check | Observed result |
|---|---|
| Demo seed through all four local file adapters | 6 accepted records per side, 1 quarantined row, 2 matched keys and 6 breaks |
| Azure release artifacts | .NET 10 API and Function ZIPs built and idempotent EF migration SQL generated locally. The migration script executed twice against a clean SQL Server database and left one migration record and the audit trigger. The published API served the SPA in Production and rejected a demo identity with HTTP 401. Bicep lint and compilation succeeded. |

Azure deployment, live identity, native amd64 throughput, Azure SQL throughput and cloud alert delivery are **not yet measured**. See [Next steps](NEXT_STEPS.md).
