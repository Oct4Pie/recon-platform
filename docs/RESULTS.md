# Results

December 5, 2026. Mac17,7 with 18 cores and 128 GiB RAM. Colima Rosetta VM with 8 vCPUs and 24 GiB RAM. amd64 SQL Server Developer 2022 build 16.0.4315.2, .NET SDK 9.0.321, runtime 9.0.23 and Node 22.18.0.

Fresh clones passed 45 tests (43 xUnit, 2 Playwright), then 48 (46 xUnit, 2 Playwright). The four demo feeds gave 6 records per side, 1 rejection, 2 matches and 6 breaks.

## Reconciliation benchmark

One date, 1,000,000 trades per side, default keys, zero tolerances. Every 1,000th external trade differs by one unit. Result: 999,000 matches and 1,000 quantity breaks.

| Comparison | First clone | Final clone |
|---|---:|---:|
| First after seeding | 5,851.0 ms | 3,766.1 ms |
| Repeat 1 | 3,476.7 ms | 2,804.7 ms |
| Repeat 2 | 4,683.7 ms | 2,221.2 ms |
| Median | 4,683.7 ms | 2,804.7 ms |

Times include SQL, break writes and audit. Startup, seeding and plan capture are excluded. Seeding can warm buffers. Shared host, sparse breaks, no duplicates.

Actual plan for [Matching.sql](../src/Recon.Core/Matching.sql): two covering seeks on `IX_Records_Match`, 1,000,000 rows each. Keys are date, side, kind, trade ID, account and security. Includes are quantity, price and settlement. Full outer merge join at DOP 8, 1.00 million rows against 1.50 million estimated. Join and temp table write: 7,727 ms, 12,424 KB grant, no spill warning.

```bash
RECON_BENCHMARK_PLAN="$PWD/artifacts/plans" ./scripts/test.sh
```

Timings go to `.local/logs/recon.trx`. Plans are Showplan XML.

## Release checks

Bicep 0.49.2 lint and compile, .NET 10 ZIP builds and `actionlint` passed. Two migration runs left 1 record and the audit trigger. Production served the site and gave demo identity HTTP 401.

NuGet reported 0 advisories on .NET 9 and 10. npm reported 0 in production dependencies and 4 moderate entries through unused Karma tooling. See the [roadmap](ROADMAP.md) for live checks.
