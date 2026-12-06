using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Recon.Core;
using Xunit;

namespace Recon.Tests;

[Collection("SQL")]
public sealed class IngestionRecoveryTests(SqlFixture fixture)
{
    private const string Header = "kind,id,account,security,date,quantity,price,settlement\n";
    private static readonly DateOnly Date = new(2025, 7, 9);
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    public async Task FailureAfterFlushingRowsRollsBackEverythingAndReplayCommits()
    {
        await AddAliasesAsync(Side.Internal, "RECOVERY");
        var valid = Enumerable.Range(1, 1001).Select(i => $"trade,T{i},RECOVERY,RECOVERY-ASSET,{Date:yyyy-MM-dd},1,2,{Date:yyyy-MM-dd}");
        var bytes = Encoding.UTF8.GetBytes(Header + string.Join('\n', valid.Prepend("bad,row")));
        var notice = new FileNotice("internal-recovery.csv", FileNotice.Digest(bytes));
        var fault = new FailAfterAuditInsert();
        await using (var db = fixture.Open(fault))
            await Assert.ThrowsAsync<InjectedWriteFailure>(() => new Ingestion(db).ProcessAsync(notice, bytes, Ct));

        Assert.True(fault.ReceiptId > 0);
        await using (var read = fixture.Open())
        {
            Assert.False(await read.Receipts.AnyAsync(x => x.Hash == notice.Hash, Ct));
            Assert.False(await read.Records.AnyAsync(x => x.ReceiptId == fault.ReceiptId, Ct));
            Assert.False(await read.Quarantine.AnyAsync(x => x.ReceiptId == fault.ReceiptId, Ct));
            Assert.False(await read.Audit.AnyAsync(x => x.Entity == "receipt" && x.EntityId == fault.ReceiptId, Ct));
        }

        await using var retry = fixture.Open();
        var receipt = await new Ingestion(retry).ProcessAsync(notice, bytes, Ct);
        Assert.Equal((1001, 1), (receipt.Accepted, receipt.Rejected));
        Assert.Equal(1001, await retry.Records.CountAsync(x => x.ReceiptId == receipt.Id, Ct));
        var row = await retry.Quarantine.SingleAsync(x => x.ReceiptId == receipt.Id, Ct);
        Assert.Equal((2, "bad,row"), (row.Line, row.Raw));
        Assert.Equal(1, await retry.Audit.CountAsync(x => x.Entity == "receipt" && x.EntityId == receipt.Id, Ct));
    }

    [Fact]
    public async Task DigestMismatchWritesNothingAndIdenticalBytesAreDistinctBySideAndFormat()
    {
        await AddAliasesAsync(Side.Internal, "DIGEST");
        await AddAliasesAsync(Side.External, "DIGEST");
        var bytes = Encoding.UTF8.GetBytes(Header + $"trade,T1,DIGEST,DIGEST-ASSET,{Date:yyyy-MM-dd},1,2,{Date:yyyy-MM-dd}");
        var hash = FileNotice.Digest(bytes);
        await using var db = fixture.Open();
        var ingestion = new Ingestion(db);
        var notice = new FileNotice("internal-digest.csv", hash);
        await Assert.ThrowsAsync<InputException>(() => ingestion.ProcessAsync(notice, [.. bytes, 32], Ct));
        Assert.False(await db.Receipts.AnyAsync(x => x.Hash == hash, Ct));

        var internalCsv = await ingestion.ProcessAsync(notice, bytes, Ct);
        var externalCsv = await ingestion.ProcessAsync(new("external-digest.csv", hash), bytes, Ct);
        var internalJson = await ingestion.ProcessAsync(new("internal-digest.json", hash), bytes, Ct);
        Assert.Equal(3, await db.Receipts.CountAsync(x => x.Hash == hash, Ct));
        Assert.Equal((1, 1, 1), (internalCsv.Accepted, externalCsv.Accepted, internalJson.Rejected));
        Assert.Equal(Side.Internal, await db.Records.Where(x => x.ReceiptId == internalCsv.Id).Select(x => x.Side).SingleAsync(Ct));
        Assert.Equal(Side.External, await db.Records.Where(x => x.ReceiptId == externalCsv.Id).Select(x => x.Side).SingleAsync(Ct));
    }

    [Fact]
    public async Task ConcurrentOverlappingAliasInsertsCommitOneIntervalAndAudit()
    {
        async Task<Alias?> AddAsync(string canonical, DateOnly start)
        {
            await using var db = fixture.Open();
            try
            {
                return await new ReferenceData(db).AddAsync(
                    new(Side.Internal, ReferenceKind.Account, "ALIASRACE", canonical, start, null), "test", Ct);
            }
            catch (ConflictException)
            {
                return null;
            }
        }

        var results = await Task.WhenAll(AddAsync("FIRST", Date), AddAsync("SECOND", Date.AddDays(1)));
        var winner = Assert.Single(results.OfType<Alias>());
        await using var read = fixture.Open();
        Assert.Equal(winner.Id, await read.Aliases.Where(x => x.Code == "ALIASRACE").Select(x => x.Id).SingleAsync(Ct));
        Assert.Equal(1, await read.Audit.CountAsync(x => x.Entity == "alias" && x.EntityId == winner.Id, Ct));
    }

    private async Task AddAliasesAsync(Side side, string account)
    {
        await using var db = fixture.Open();
        var aliases = new ReferenceData(db);
        await aliases.AddAsync(new(side, ReferenceKind.Account, account, "AC", Date, null), "test", Ct);
        await aliases.AddAsync(new(side, ReferenceKind.Security, account + "-ASSET", "SEC", Date, null), "test", Ct);
    }

    private sealed class InjectedWriteFailure : Exception;

    private sealed class FailAfterAuditInsert : SaveChangesInterceptor
    {
        public long ReceiptId { get; private set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            var audit = eventData.Context!.ChangeTracker.Entries<AuditEvent>()
                .SingleOrDefault(x => x.Entity.Entity == "receipt");
            if (audit is not null)
            {
                ReceiptId = audit.Entity.EntityId;
                throw new InjectedWriteFailure();
            }
            return ValueTask.FromResult(result);
        }
    }
}
