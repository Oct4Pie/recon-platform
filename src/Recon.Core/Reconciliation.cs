using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Recon.Core;

public sealed record MatchRules(bool UseId = true, bool UseAccount = true, bool UseSecurity = true,
    decimal Quantity = 0, decimal Price = 0, int SettlementDays = 0)
{
    public void Validate()
    {
        if (!(UseAccount || UseSecurity))
            throw new InputException("Select account or security so position keys can distinguish records.");
        if (Quantity < 0 || Price < 0 || SettlementDays is < 0 or > 366 ||
            Quantity >= 10_000_000_000_000m || Price >= 10_000_000_000_000m ||
            decimal.Round(Quantity, 6) != Quantity || decimal.Round(Price, 6) != Price)
            throw new InputException("Use non-negative decimal(19,6) tolerances and 0–366 settlement days.");
    }
}

public sealed class Reconciliation(ReconDb db)
{
    private static readonly string Sql = LoadSql();

    public async Task<Run> RunAsync(DateOnly date, MatchRules rules, string actor, CancellationToken ct,
        DateOnly? scheduledSlot = null)
    {
        if (date == default)
            throw new InputException("Select a business date.");
        rules.Validate();

        // Serializable keeps both sides stable through the comparison, even on local SQL
        // Server databases where READ_COMMITTED_SNAPSHOT is off by default.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (scheduledSlot.HasValue)
        {
            await SqlLock.AcquireAsync(db, $"schedule:{scheduledSlot:yyyy-MM-dd}", ct);
            var prior = await db.Runs.AsNoTracking().SingleOrDefaultAsync(x => x.ScheduledSlot == scheduledSlot, ct);
            if (prior is not null)
                return prior;
        }
        var run = new Run { BusinessDate = date, ScheduledSlot = scheduledSlot, Rules = JsonSerializer.Serialize(rules) };
        db.Runs.Add(run);
        await db.SaveChangesAsync(ct);

        await using var command = (SqlCommand)db.Database.GetDbConnection().CreateCommand();
        command.Transaction = (SqlTransaction)transaction.GetDbTransaction();
        command.CommandText = Sql;
        command.CommandTimeout = 300;
        command.Parameters.AddWithValue("@Run", run.Id);
        command.Parameters.AddWithValue("@Date", date);
        command.Parameters.AddWithValue("@UseId", rules.UseId);
        command.Parameters.AddWithValue("@UseAccount", rules.UseAccount);
        command.Parameters.AddWithValue("@UseSecurity", rules.UseSecurity);
        AddDecimal("@Quantity", rules.Quantity);
        AddDecimal("@Price", rules.Price);
        command.Parameters.AddWithValue("@Settlement", rules.SettlementDays);

        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            await reader.ReadAsync(ct);
            run.Matched = reader.GetInt32(0);
            run.Breaks = reader.GetInt32(1);
            run.InternalRows = reader.GetInt32(2);
            run.ExternalRows = reader.GetInt32(3);
        }
        db.Append(actor, "run", run.Id, "compare", new { run.BusinessDate, rules, run.Matched, run.Breaks });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return run;

        void AddDecimal(string name, decimal value)
        {
            var parameter = command.Parameters.Add(name, SqlDbType.Decimal);
            parameter.Precision = 19;
            parameter.Scale = 6;
            parameter.Value = value;
        }
    }

    private static string LoadSql()
    {
        using var reader = new StreamReader(typeof(Reconciliation).Assembly.GetManifestResourceStream("Recon.Core.Matching.sql")!);
        return reader.ReadToEnd();
    }
}
