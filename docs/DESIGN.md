# Reconciliation platform design

Operations needs to compare the internal book against an external statement, explain differences, and retain who decided what. A reconciliation run is an immutable comparison for a business date. Breaks belong to that run and carry their own review history.

```mermaid
flowchart LR
    Upload[Source file upload] --> Blob[Blob inbox]
    Blob --> Function[Blob-triggered .NET Function]
    Function --> Bus[Service Bus queue]
    Bus --> Worker[Ingestion background service]
    Worker --> SQL[(Azure SQL)]
    Clock[Daily scheduler] --> Engine[Set-based reconciliation]
    Analyst[Angular operations console] --> API[ASP.NET Core API]
    API --> Blob
    API --> Engine
    API --> SQL
    Engine --> SQL
    Function --> Insights[Application Insights]
    API --> Insights
```

## Data and transaction boundaries

- File names declare the source and the format. The Function validates the file envelope, hashes the bytes and sends a small message containing the blob name and digest. The worker re-reads the blob, verifies the digest and normalizes each row. Blob names are unique per upload and the service never overwrites them. A blob changed by an external writer fails digest verification. Files are capped at 8 MiB.
- A transaction commits the file receipt, normalized rows, quarantine rows and audit event together. The unique receipt key is (source, format, SHA-256). Two sources may legitimately send identical bytes. The worker acknowledges only after commit. A SQL application lock serializes writers for the same receipt. Malformed transport messages are dead-lettered and transient failures are retried by the broker.
- Parsers produce raw fields. Versioned normalizers and effective-dated security/account aliases produce canonical IDs, quantities, prices and trade/settlement dates. The date selects aliases with inclusive start and exclusive end. Quarantine records preserve the line number, original text and reason. Dates represent business dates without time zones. Audit timestamps use UTC.
- One grouped SQL relation per side reduces each match key to one row. A full outer join finds missing sides and comparisons. Duplicate keys become breaks, since pairing them arbitrarily could hide an error. Position and trade groups are distinct. Tolerances are absolute and inclusive. A run records the configuration used. The same SQL runs on demand and on schedule. The scheduled slot is unique per UTC date.
- Workflow updates and audit appends commit together. Optimistic concurrency protects the break version. The approver must differ from the adjustment proposer, even when the proposer has both roles. Audit rows are append-only at the SQL boundary for normal DML. Cloud operators still need database access controls and retention.
- One deployable API hosts the Angular console and background workers. Request scopes own their EF context. Background services create a scope for each delivery or scheduled run. Authentication uses Entra bearer tokens with application roles. The local role switch is available only under explicit development configuration and binds to loopback by default.

## Alternatives considered

- Matching EF entities in memory would transfer both books across the network and create a managed object for each row. SQL does grouping and joins against the date/side index and returns counts and breaks.
- Putting file bytes or one message per row in Service Bus would add broker size constraints or require cross-message bookkeeping. A blob pointer and one SQL transaction per bounded file give simpler replay semantics.
- FIFO cannot guarantee exactly-once database effects. Durable receipts and explicit settlement keep re-delivery safe.
- In-place reruns would overwrite decisions or make prior reports unrepeatable. Each run owns its own breaks and summaries.
- Applying adjustments to source data would need book-of-record integration. Approval here records the disposition and proposal in the audit trail.
- Azure infrastructure is provisioned from Bicep after approval. Local verification uses SQL Server, Azurite and the Service Bus emulator in Docker.
