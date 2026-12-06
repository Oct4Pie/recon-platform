# Roadmap

- Run the Azure demo with live Entra roles, then verify ingestion and dead-letter alert emails and the workbook. Benchmark native amd64 SQL Server and Azure SQL before sizing the database. [Azure runbook](AZURE.md)
- Test message lock expiry, host restarts and termination between SQL commit and acknowledgement. The emulator suite covers dead-letter state, and SQL tests cover replay.
- Move on-demand comparisons to a job if measured runtimes exceed proxy timeouts. Today the HTTP request stays open for the run.
- Add alias retirement before remapping codes with open-ended intervals. Replaying identical bytes keeps the first receipt and its quarantine results.
- Current scope is one organization, two books and one-to-one matching. Netting, partial fills, multi-custodian allocation, cash and FX conversion, and posting or reversing adjustments need separate workflows.
