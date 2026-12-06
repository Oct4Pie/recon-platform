using System.Data;
using System.Diagnostics;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Recon.Core;
using Xunit;
using Xunit.Abstractions;

namespace Recon.Tests;

[Collection("SQL")]
public sealed class BenchmarkTests(SqlFixture fixture, ITestOutputHelper output)
{
    private static readonly DateOnly Date = new(2025, 12, 31);
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    [Trait("Category", "Benchmark")]
    public async Task ReconcilesOneMillionRowsPerSide()
    {
        await using var db = fixture.Open();
        db.Database.SetCommandTimeout(300);
        await db.Database.ExecuteSqlAsync($"""
            INSERT dbo.Receipts (BlobName, Hash, Side, Format, MappingVersion, Accepted, Rejected, ReceivedAt)
            VALUES ('internal-benchmark.csv', 'BENCHMARK', 0, 0, 1, 1000000, 0, SYSDATETIMEOFFSET()),
                   ('external-benchmark.csv', 'BENCHMARK', 1, 0, 1, 1000000, 0, SYSDATETIMEOFFSET());

            INSERT dbo.Records (ReceiptId, Line, Side, Kind, BusinessDate, ExternalId,
                Account, Security, Quantity, Price, Settlement)
            SELECT r.Id, value, r.Side, 0, {Date},
                CONCAT('TRADE-', RIGHT(CONCAT('0000000', value), 7)),
                CONCAT('AC-', value % 50), CONCAT('SEC-', value % 2000),
                100 + CASE WHEN r.Side = 1 AND value % 1000 = 0 THEN 1 ELSE 0 END,
                25.10, DATEADD(day, 2, {Date})
            FROM dbo.Receipts r
            CROSS JOIN GENERATE_SERIES(1, 1000000)
            WHERE r.Hash = 'BENCHMARK';
            """, Ct);
        var engine = new Reconciliation(db);
        Run? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var stopwatch = Stopwatch.StartNew();
            last = await engine.RunAsync(Date, new(), "benchmark", Ct);
            stopwatch.Stop();
            Assert.Equal((1_000_000, 1_000_000, 999_000, 1_000),
                (last.InternalRows, last.ExternalRows, last.Matched, last.Breaks));
            output.WriteLine($"Comparison {attempt}: {stopwatch.Elapsed.TotalMilliseconds:F1} ms");
        }

        var path = Environment.GetEnvironmentVariable("RECON_BENCHMARK_PLAN");
        if (!string.IsNullOrWhiteSpace(path))
            await CapturePlanAsync(last!.Id, path);
    }

    private async Task CapturePlanAsync(long runId, string directory)
    {
        Directory.CreateDirectory(directory);
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, Ct);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 300;
        using var sql = new StreamReader(typeof(Reconciliation).Assembly.GetManifestResourceStream("Recon.Core.Matching.sql")!);
        command.CommandText = "SET STATISTICS XML ON;";
        await command.ExecuteNonQueryAsync(Ct);
        command.CommandText = await sql.ReadToEndAsync(Ct);
        command.Parameters.AddWithValue("@Run", runId);
        command.Parameters.AddWithValue("@Date", Date);
        command.Parameters.AddWithValue("@UseId", true);
        command.Parameters.AddWithValue("@UseAccount", true);
        command.Parameters.AddWithValue("@UseSecurity", true);
        command.Parameters.AddWithValue("@Quantity", 0m);
        command.Parameters.AddWithValue("@Price", 0m);
        command.Parameters.AddWithValue("@Settlement", 0);
        var index = 0;
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            do
            {
                if (reader.FieldCount != 1 ||
                    !reader.GetName(0).Contains("Showplan", StringComparison.OrdinalIgnoreCase))
                    continue;
                while (await reader.ReadAsync(Ct))
                {
                    var path = Path.Combine(directory, $"matching-{++index}.sqlplan");
                    var plan = XDocument.Parse(reader.GetString(0));
                    await File.WriteAllTextAsync(path, plan.ToString(), Ct);
                }
            } while (await reader.NextResultAsync(Ct));
        }
        await transaction.RollbackAsync(Ct);
        Assert.True(index > 0, "Expected actual XML query plans from SQL Server.");
        output.WriteLine($"Captured {index} actual SQL plans.");
    }
}
