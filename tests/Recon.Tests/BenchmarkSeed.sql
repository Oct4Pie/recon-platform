-- Synthetic workload used by the benchmark. Apply only to a disposable database.
SET XACT_ABORT ON;
DECLARE @Date date = '2025-12-31';
IF EXISTS (SELECT 1 FROM dbo.Records WHERE BusinessDate = @Date)
    THROW 51003, 'The benchmark date already has records.', 1;

BEGIN TRANSACTION;
INSERT dbo.Receipts (BlobName, Hash, Side, Format, MappingVersion, Accepted, Rejected, ReceivedAt)
VALUES ('internal-benchmark.csv', 'BENCHMARK', 0, 0, 1, 1000000, 0, SYSDATETIMEOFFSET()),
       ('external-benchmark.csv', 'BENCHMARK', 1, 0, 1, 1000000, 0, SYSDATETIMEOFFSET());

INSERT dbo.Records (ReceiptId, Line, Side, Kind, BusinessDate, ExternalId,
    Account, Security, Quantity, Price, Settlement)
SELECT r.Id, value, r.Side, 0, @Date,
    CONCAT('TRADE-', RIGHT(CONCAT('0000000', value), 7)),
    CONCAT('AC-', value % 50), CONCAT('SEC-', value % 2000),
    100 + CASE WHEN r.Side = 1 AND value % 1000 = 0 THEN 1 ELSE 0 END,
    25.10, DATEADD(day, 2, @Date)
FROM dbo.Receipts r
CROSS JOIN GENERATE_SERIES(1, 1000000)
WHERE r.Hash = 'BENCHMARK';
COMMIT;
