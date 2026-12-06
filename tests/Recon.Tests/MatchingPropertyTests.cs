using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recon.Core;
using Xunit;

namespace Recon.Tests;

[Collection("SQL")]
public sealed class MatchingPropertyTests(SqlFixture fixture)
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Theory]
    [InlineData(42)]
    [InlineData(27183)]
    [InlineData(90210)]
    public async Task SqlAgreesWithReferenceComparisonForEverySupportedKey(int seed)
    {
        var date = new DateOnly(2025, 10, 1).AddDays(seed % 29);
        var random = new Random(seed);
        await using var db = fixture.Open();
        var books = new List<BookRecord>();
        foreach (var side in Enum.GetValues<Side>())
        {
            var receipt = new Receipt { BlobName = "generated.csv", Hash = seed.ToString(), Side = side };
            db.Receipts.Add(receipt);
            await db.SaveChangesAsync(Ct);
            for (var line = 1; line <= 60; line++)
            {
                var kind = line % 5 == 0 ? RecordKind.Position : RecordKind.Trade;
                books.Add(new()
                {
                    ReceiptId = receipt.Id,
                    Side = side,
                    Line = line,
                    Kind = kind,
                    BusinessDate = line % 11 == 0 ? date.AddDays(1) : date,
                    ExternalId = kind == RecordKind.Trade ? $"T{random.Next(8)}" : "",
                    Account = $"A{random.Next(3)}",
                    Security = $"S{random.Next(3)}",
                    Quantity = random.Next(-3, 4) * 0.000001m,
                    Price = random.Next(5) * 0.000001m,
                    Settlement = date.AddDays(random.Next(5))
                });
            }
        }
        db.Records.AddRange(books);
        await db.SaveChangesAsync(Ct);

        foreach (var useId in new[] { false, true })
            foreach (var (useAccount, useSecurity) in new[] { (true, true), (true, false), (false, true) })
            {
                var rules = new MatchRules(useId, useAccount, useSecurity, 0.000001m, 0.000002m, 1);
                var expected = Compare(books.Where(x => x.BusinessDate == date), rules);
                var run = await new Reconciliation(db).RunAsync(date, rules, "generated", Ct);
                Assert.Equal(rules, JsonSerializer.Deserialize<MatchRules>(run.Rules));
                Assert.Equal((expected.Sum(x => x.InternalCount), expected.Sum(x => x.ExternalCount),
                        expected.Count(x => x.Flags == 0), expected.Count(x => x.Flags != 0)),
                    (run.InternalRows, run.ExternalRows, run.Matched, run.Breaks));
                var actual = await db.Breaks.AsNoTracking().Where(x => x.RunId == run.Id).ToArrayAsync(Ct);
                Assert.Equal(expected.Where(x => x.Flags != 0).OrderBy(x => x.Key),
                    actual.Select(x => new Outcome((x.Kind, x.ExternalId, x.Account, x.Security), x.Flags,
                        x.InternalCount, x.ExternalCount, x.InternalQuantity, x.ExternalQuantity, x.InternalPrice,
                        x.ExternalPrice, x.InternalSettlement, x.ExternalSettlement)).OrderBy(x => x.Key));
            }
    }

    [Fact]
    public async Task ConcurrentSchedulersShareOneEmptyRunAndAudit()
    {
        var date = new DateOnly(2050, 2, 1);
        var slot = date.AddDays(1);
        async Task<Run> RunAsync()
        {
            await using var db = fixture.Open();
            return await new Reconciliation(db).RunAsync(date, new(), "scheduler", Ct, slot);
        }

        var runs = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RunAsync()));
        var winner = runs[0];
        Assert.All(runs, run => Assert.Equal(winner.Id, run.Id));
        Assert.Equal((0, 0, 0, 0), (winner.InternalRows, winner.ExternalRows, winner.Matched, winner.Breaks));
        await using var read = fixture.Open();
        Assert.Equal(1, await read.Runs.CountAsync(x => x.ScheduledSlot == slot, Ct));
        Assert.Equal(1, await read.Audit.CountAsync(x => x.Entity == "run" && x.EntityId == winner.Id, Ct));
    }

    private static Outcome[] Compare(IEnumerable<BookRecord> records, MatchRules rules) => records
        .GroupBy(x => (x.Kind, rules.UseId ? x.ExternalId : "", rules.UseAccount ? x.Account : "",
            rules.UseSecurity ? x.Security : ""))
        .Select(group =>
        {
            var internalBook = group.Where(x => x.Side == Side.Internal).ToArray();
            var externalBook = group.Where(x => x.Side == Side.External).ToArray();
            var i = internalBook.Length == 1 ? internalBook[0] : null;
            var e = externalBook.Length == 1 ? externalBook[0] : null;
            Difference flags = 0;
            if (internalBook.Length == 0) flags |= Difference.MissingInternal;
            if (externalBook.Length == 0) flags |= Difference.MissingExternal;
            if (internalBook.Length > 1 || externalBook.Length > 1) flags |= Difference.DuplicateKey;
            if (i is not null && e is not null)
            {
                if (Math.Abs(i.Quantity - e.Quantity) > rules.Quantity) flags |= Difference.Quantity;
                if (Math.Abs(i.Price - e.Price) > rules.Price) flags |= Difference.Price;
                if (Math.Abs(i.Settlement.DayNumber - e.Settlement.DayNumber) > rules.SettlementDays)
                    flags |= Difference.Settlement;
            }
            return new Outcome(group.Key, flags, internalBook.Length, externalBook.Length, i?.Quantity,
                e?.Quantity, i?.Price, e?.Price, i?.Settlement, e?.Settlement);
        }).ToArray();

    private sealed record Outcome((RecordKind, string, string, string) Key, Difference Flags,
        int InternalCount, int ExternalCount, decimal? InternalQuantity, decimal? ExternalQuantity,
        decimal? InternalPrice, decimal? ExternalPrice, DateOnly? InternalSettlement, DateOnly? ExternalSettlement);
}
