using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using CsvHelper;
using Microsoft.EntityFrameworkCore;
using Recon.Core;
using Xunit;

namespace Recon.Tests;

[Collection("SQL")]
public sealed class ReportTests(SqlFixture fixture)
{
    [Fact]
    public async Task QuarantinePreviewsBoundLargeRowsWithoutLosingTheOriginal()
    {
        await using var db = fixture.Open();
        var receipt = new Receipt { BlobName = "internal-quarantine-preview.json", Hash = "preview" };
        db.Receipts.Add(receipt);
        await db.SaveChangesAsync();
        var raw = new string('x', 4095) + "🏦" + new string(' ', 8192);
        db.Quarantine.AddRange(
            new QuarantineRow { ReceiptId = receipt.Id, Line = 1, Raw = raw, Reason = "Invalid row." },
            new QuarantineRow { ReceiptId = receipt.Id, Line = 2, Raw = "short", Reason = "Invalid row." });
        await db.SaveChangesAsync();

        await using var api = fixture.Api();
        using var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Demo-User", "alex");
        var rows = await client.GetFromJsonAsync<JsonElement[]>($"/api/receipts/{receipt.Id}/quarantine");
        Assert.Collection(rows!,
            large =>
            {
                Assert.True(large.GetProperty("rawTruncated").GetBoolean());
                Assert.Equal(raw[..4095], large.GetProperty("raw").GetString());
            },
            small =>
            {
                Assert.False(small.GetProperty("rawTruncated").GetBoolean());
                Assert.Equal("short", small.GetProperty("raw").GetString());
            });
        Assert.Equal(raw, await db.Quarantine.AsNoTracking()
            .Where(x => x.ReceiptId == receipt.Id && x.Line == 1).Select(x => x.Raw).SingleAsync());
    }

    [Fact]
    public async Task DailyReportUsesLatestRunWhileHistoricalPagesAndCsvStayWithOriginalRun()
    {
        var date = new DateOnly(2051, 3, 10);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await using var db = fixture.Open();
        var receipt = new Receipt { BlobName = "internal-report.csv", Hash = "report" };
        db.Receipts.Add(receipt);
        await db.SaveChangesAsync(ct);
        BookRecord Trade(Receipt source, int line, string externalId) => new()
        {
            ReceiptId = source.Id,
            Side = source.Side,
            Line = line,
            Kind = RecordKind.Trade,
            ExternalId = externalId,
            Account = "AC",
            Security = "SEC",
            Quantity = 9999999999999.999999m,
            Price = 2,
            BusinessDate = date,
            Settlement = date
        };

        db.Records.AddRange(Enumerable.Range(1, 101).Select(i => Trade(receipt, i, $"T{i:D3}")));
        await db.SaveChangesAsync(ct);
        var recon = new Reconciliation(db);
        var original = await recon.RunAsync(date, new(), "analyst", ct);
        var originalBreaks = await db.Breaks.AsNoTracking().Where(x => x.RunId == original.Id)
            .OrderBy(x => x.Id).ToArrayAsync(ct);
        const string assignee = "=Team,\"NY\"";
        await new Workflow(db).ChangeAsync(originalBreaks[0].Id,
            new(BreakAction.Assign, originalBreaks[0].Version, null, assignee), new("alex", true, false), ct);

        // The late book matches one prior break. It has its own receipt and line number.
        var lateReceipt = new Receipt { BlobName = "external-report.csv", Hash = "late-report", Side = Side.External };
        db.Receipts.Add(lateReceipt);
        await db.SaveChangesAsync(ct);
        db.Records.Add(Trade(lateReceipt, 1, originalBreaks[0].ExternalId));
        await db.SaveChangesAsync(ct);
        var latest = await recon.RunAsync(date, new(), "analyst", ct);

        await using var api = fixture.Api();
        api.Server.PreserveExecutionContext = true;
        using var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Demo-User", "blair");
        var path = $"/api/runs/{original.Id}/breaks";
        async Task<JsonElement[]> PageAsync(string url) =>
            (await client.GetFromJsonAsync<JsonElement[]>(url, ct))!;
        static long Id(JsonElement value) => value.GetProperty("id").GetInt64();

        var first = await PageAsync(path);
        Assert.Equal(100, first.Length);
        Assert.Equal("9999999999999.999999", first[0].GetProperty("internalQuantity").GetString());
        var last = Assert.Single(await PageAsync(path + $"?after={Id(first[^1])}"));
        Assert.Equal(originalBreaks.Select(x => x.Id), first.Select(Id).Append(Id(last)));
        Assert.Empty(await PageAsync(path + $"?after={Id(last)}"));
        Assert.Equal(originalBreaks[0].Id, Id(Assert.Single(await PageAsync(path + "?status=Assigned"))));
        Assert.Empty(await PageAsync($"/api/runs/{latest.Id}/breaks?status=Assigned"));

        var summary = await client.GetFromJsonAsync<JsonElement>($"/api/reports/daily?date={date:yyyy-MM-dd}", ct);
        var run = summary.GetProperty("run");
        Assert.Equal(latest.Id, Id(run));
        Assert.Equal((1, 100), (run.GetProperty("matched").GetInt32(), run.GetProperty("breaks").GetInt32()));
        var status = Assert.Single(summary.GetProperty("statuses").EnumerateArray());
        Assert.Equal(("Open", 100), (status.GetProperty("status").GetString(), status.GetProperty("count").GetInt32()));
        var flags = Assert.Single(summary.GetProperty("differences").EnumerateArray());
        Assert.Equal(("MissingExternal", 100), (flags.GetProperty("flags").GetString(), flags.GetProperty("count").GetInt32()));

        var originalCulture = CultureInfo.CurrentCulture;
        HttpResponseMessage export;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            export = await client.GetAsync($"/api/runs/{original.Id}/export", ct);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
        using var response = export;
        export.EnsureSuccessStatusCode();
        Assert.Equal("text/csv", export.Content.Headers.ContentType?.MediaType);
        using var csv = new CsvReader(new StringReader(await export.Content.ReadAsStringAsync(ct)), CultureInfo.InvariantCulture);
        Assert.True(csv.Read());
        csv.ReadHeader();
        foreach (var expected in originalBreaks)
        {
            Assert.True(csv.Read());
            Assert.Equal(expected.Id, csv.GetField<long>("Id"));
            Assert.Equal(9999999999999.999999m, csv.GetField<decimal>("InternalQuantity"));
            Assert.Empty(csv.GetField("ExternalQuantity")!);
            Assert.Equal("2051-03-10", csv.GetField("InternalSettlement"));
            Assert.Equal(expected == originalBreaks[0] ? "'" + assignee : "", csv.GetField("Assignee"));
        }
        Assert.False(csv.Read());
    }
}
