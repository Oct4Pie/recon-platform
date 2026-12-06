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
- Parsers produce raw fields. Versioned normalizers and effective-dated security/account aliases produce canonical IDs, quantities, prices and trade/settlement dates. The date selects aliases with inclusive start and exclusive end. Quarantine records preserve the line number, original text and reason. The receipt API returns bounded previews to the console. Dates represent business dates without time zones. Audit timestamps use UTC.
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

## Code boundaries

- `Recon.Core` owns parsers, normalization, database entities and migrations, reconciliation SQL, and workflow rules. It has no HTTP or Functions dependencies.
- `Recon.Functions` owns the Azure Blob trigger. `Recon.Api` owns authorization, uploads, reports, and scoped ingestion and reconciliation workers.
- Angular runs at the API origin. MSAL obtains an access token for the single-tenant API, which validates the tenant, audience, delegated scope and app roles. The local demo substitutes explicitly configured identities. The API uses managed identity for SQL, Blob Storage, Service Bus and the SQL connection setting in Key Vault. The Function uses its own identity.
- Development targets .NET 9 and C# 13 as requested. Azure release builds use the same source with .NET 10 and matching EF packages. Microsoft ended support for the Azure Functions .NET 9 runtime in November 2026. [Azure runtime notice](https://learn.microsoft.com/en-us/azure/azure-functions/functions-versions)
- The provided Bicep uses one dedicated Linux App Service plan for the API and polling Function. That keeps the host model the same as the local run and allows identity-based Functions host storage. ZIP deployment, RBAC, one SQL migration principal, App Insights, a workbook and two alert rules are defined in infrastructure and the release workflow. [Functions host storage and identity](https://learn.microsoft.com/en-us/azure/azure-functions/manage-connections?tabs=host%2Cidentity)

## Matching and workflow semantics

`Records` is append-only through the application. A configurable key always contains record kind plus one or more enabled dimensions. A position has no trade ID and groups by the enabled account/security dimensions. A default trade key uses trade ID, canonical account and canonical security. With account or security mismatches on enabled keys, the comparison yields missing-side breaks, which makes changing a key a deliberate policy decision. One matched key consumes exactly one record per side. A duplicate can also be missing a counterpart, so flags are cumulative. Quantity and price are absolute decimal differences. The break API sends amounts as decimal strings so the browser can display every stored digit. Settlement tolerance counts calendar days.

Comparison uses a serializable SQL transaction, so ingestion for the same date can wait while the comparison reads the books. This keeps the observed keys and counts stable without requiring database-level snapshot configuration. The scheduler tries the prior UTC business date after the configured hour. SQL keeps one run per scheduled UTC day. Missed days and late or corrected files can be run on demand. The daily summary uses the latest run for its business date, with the current workflow statuses. Prior runs and their exports remain accessible.

An analyst or admin can assign, escalate, comment, resolve a break with a rationale or propose an adjustment. An approver or admin can review an adjustment. Rejecting it reopens the break, keeping any assignment. Comments are supported during and after review. The persisted rowversion detects stale transitions. The append-only audit trigger prevents edits even through ordinary SQL DML. An authorized database owner can still change the schema or retention policy.
