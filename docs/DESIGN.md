# Design

```mermaid
flowchart LR
    Desk[Angular console] --> API[ASP.NET Core API]
    API --> Inbox[Blob inbox]
    Inbox --> Trigger[Blob trigger]
    Trigger --> Bus[Service Bus]
    Bus --> Worker[Ingestion worker]
    Worker --> SQL[(SQL Server)]
    API --> SQL
    API --> Match[Reconciliation SQL]
    Scheduler[Daily scheduler] --> Match
    Match --> SQL
    API --> Logs[Application Insights]
    Trigger --> Logs
```

- Send a blob name and SHA-256 digest. The worker can check the stored bytes on replay. Putting bytes or individual rows on the queue adds broker limits or requires assembling the file again.
- Commit the receipt, accepted rows, quarantine and audit together, then acknowledge. A SQL lock and unique key on source, format and digest make replay safe across workers. Queue order alone can't protect a commit followed by a lost acknowledgement.
- Resolve account and security aliases on the business date, including the start and excluding the end of each interval. Using current aliases for older records would change their meaning. Business dates have no time zone. Audit timestamps are UTC.
- Group by record kind and the configured key before a full outer join. Report duplicate and missing-side flags together when both apply. Pairing duplicates arbitrarily could hide errors, and loading both books into EF would transfer every row.
- Compare inside a serializable transaction so the counts and breaks see the same keys. Snapshot isolation needs database setup. Serializable can delay ingestion for the same date.
- Write each comparison as a new run with its rules and inclusive tolerances. Replacing the previous run would erase review history. The daily report takes the latest run and its current statuses. Older runs and exports remain available.
- Use a rowversion for every workflow write, including comments, so stale state can't produce an audit event. A separate approval check compares the reviewer with the recorded proposer because one operator can hold both roles.
- Record the approved disposition in the same transaction as its audit event. Posting to the source book would need a separate integration. Rejection reopens the break and keeps its assignment. A trigger blocks ordinary audit updates and deletes. A database owner can change that protection.
- Serve the console and workers from one API host on the demo's shared Linux App Service plan. Separate hosts would add another deployment. Each delivery and scheduled comparison gets its own database scope.
- Use single-tenant Entra tokens and app roles in Azure. The local identity switch needs explicit development configuration and binds to loopback by default. Managed identities give each Azure process its own access without shared application credentials.

Trade keys can use trade ID, account and security, with account or security required for positions. Changing an enabled account or security can turn a field difference into two missing-side breaks. Quantities and prices are absolute decimal differences and travel to the browser as strings. Settlement tolerance counts calendar days.
