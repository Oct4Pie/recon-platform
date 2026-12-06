using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Recon.Core;
using Xunit;

namespace Recon.Tests;

[Collection("SQL")]
public sealed class IntegrationTests(SqlFixture fixture)
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private const string Header = "kind,id,account,security,date,quantity,price,settlement\n";

    [Fact]
    public async Task MigrationsAndAppendOnlyAuditAreEnforcedBySqlServer()
    {
        await using var db = fixture.Open();
        Assert.Single(await db.Database.GetAppliedMigrationsAsync(Ct));
        Assert.False(db.Database.HasPendingModelChanges());
        db.Append("test", "run", 100, "test", new { value = 1 });
        await db.SaveChangesAsync(Ct);
        var record = await db.Audit.SingleAsync(x => x.EntityId == 100 && x.Action == "test", Ct);
        await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.Audit SET Actor='altered' WHERE Id={record.Id}", Ct));
        await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.Audit WHERE Id={record.Id}", Ct));
        Assert.Equal("test", await db.Audit.Where(x => x.Id == record.Id).Select(x => x.Actor).SingleAsync(Ct));
    }

    [Fact]
    public async Task ConcurrentReplaysCommitOneReceiptAndRespectExclusiveReferenceEnd()
    {
        await AddAliases(Side.Internal, "REPLAY", "ASSET", new(2024, 1, 1), new(2024, 2, 1));
        await using (var db = fixture.Open())
        {
            var refs = new ReferenceData(db);
            await Assert.ThrowsAsync<ConflictException>(() =>
                refs.AddAsync(new(Side.Internal, ReferenceKind.Account, "REPLAY", "OVERLAP",
                    new DateOnly(2024, 1, 31), null), "test", Ct));
        }
        await AddAliases(Side.Internal, "REPLAY", "ASSET", new(2024, 2, 1), null, "ACCOUNT2");
        var data = Header + """
            trade,R1,REPLAY,ASSET,2024-01-31,10,30,2024-02-01
            trade,R2,REPLAY,ASSET,2024-02-01,10,30,2024-02-02
            trade,R3,REPLAY,ASSET,2023-12-31,10,30,2024-01-02
            """;
        var receipts = await Task.WhenAll(Enumerable.Range(1, 5).Select(index =>
            Ingest($"internal-replay-{index}.csv", data)));
        var receipt = receipts[0];
        Assert.All(receipts, row => Assert.Equal(receipt.Id, row.Id));
        Assert.Equal(2, receipt.Accepted);
        Assert.Equal(1, receipt.Rejected);
        await using var read = fixture.Open();
        Assert.Equal(1, await read.Receipts.CountAsync(x => x.Hash == receipt.Hash, Ct));
        Assert.Equal(new[] { "ACCOUNT", "ACCOUNT2" }, await read.Records.Where(x => x.ReceiptId == receipt.Id)
            .OrderBy(x => x.Line).Select(x => x.Account).ToArrayAsync(Ct));
        var quarantine = await read.Quarantine.SingleAsync(x => x.ReceiptId == receipt.Id, Ct);
        Assert.Equal(4, quarantine.Line);
        Assert.Contains("No effective Account", quarantine.Reason);
        Assert.Equal(1, await read.Audit.CountAsync(x => x.Entity == "receipt" && x.EntityId == receipt.Id, Ct));
    }

    [Fact]
    public async Task MatchesInclusiveTolerancesFlagsDuplicatesAndKeepsPositionsSeparate()
    {
        await AddAliases(Side.Internal, "MATCH-I", "ASSET-I");
        await AddAliases(Side.External, "MATCH-E", "ASSET-E");
        await Ingest("internal-match.csv", Header + """
            trade,MATCH,MATCH-I,ASSET-I,2025-05-01,12,30,2025-05-02
            trade,DIFF,MATCH-I,ASSET-I,2025-05-01,12,30,2025-05-02
            trade,DUP,MATCH-I,ASSET-I,2025-05-01,12,30,2025-05-02
            trade,DUP,MATCH-I,ASSET-I,2025-05-01,13,30,2025-05-02
            trade,INTERNAL,MATCH-I,ASSET-I,2025-05-01,12,30,2025-05-02
            position,,MATCH-I,ASSET-I,2025-05-01,50,30,2025-05-02
            """);
        await Ingest("external-match.csv", Header + """
            trade,MATCH,MATCH-E,ASSET-E,2025-05-01,13,31,2025-05-03
            trade,DIFF,MATCH-E,ASSET-E,2025-05-01,14,32,2025-05-04
            trade,EXTERNAL,MATCH-E,ASSET-E,2025-05-01,12,30,2025-05-02
            position,,MATCH-E,ASSET-E,2025-05-01,50,30,2025-05-02
            """);
        var date = new DateOnly(2025, 5, 1);
        await using var db = fixture.Open();
        var run = await new Reconciliation(db).RunAsync(date, new(Quantity: 1, Price: 1, SettlementDays: 1), "test", Ct);
        Assert.Equal((6, 4, 2, 4), (run.InternalRows, run.ExternalRows, run.Matched, run.Breaks));
        var flags = await db.Breaks.Where(x => x.RunId == run.Id).ToDictionaryAsync(x => x.ExternalId, x => x.Flags, Ct);
        Assert.Equal(Difference.Quantity | Difference.Price | Difference.Settlement, flags["DIFF"]);
        Assert.Equal(Difference.DuplicateKey | Difference.MissingExternal, flags["DUP"]);
        Assert.Equal(Difference.MissingExternal, flags["INTERNAL"]);
        Assert.Equal(Difference.MissingInternal, flags["EXTERNAL"]);

        var slot = date.AddDays(1);
        var grouped = await new Reconciliation(db).RunAsync(date, new(UseId: false), "scheduler", Ct, slot);
        var repeated = await new Reconciliation(db).RunAsync(date, new(), "scheduler", Ct, slot);
        Assert.Equal(grouped.Id, repeated.Id);
        Assert.Equal((1, 1), (grouped.Matched, grouped.Breaks));
    }

    [Fact]
    public async Task HttpPoliciesAndRowVersionEnforceFourEyesAndRejectStaleWrites()
    {
        await AddAliases(Side.Internal, "WORKFLOW", "WORK-ASSET");
        await Ingest("internal-workflow.csv", Header +
            "trade,WORKFLOW,WORKFLOW,WORK-ASSET,2025-06-01,12,30,2025-06-02");
        await using var db = fixture.Open();
        var run = await new Reconciliation(db).RunAsync(new(2025, 6, 1), new(), "test", Ct);
        var item = await db.Breaks.AsNoTracking().SingleAsync(x => x.RunId == run.Id, Ct);

        await using var factory = fixture.Api();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/runs", Ct)).StatusCode);

        async Task<HttpResponseMessage> Action(string user, string action, byte[] version)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/breaks/{item.Id}/actions")
            {
                Content = JsonContent.Create(new { Action = action, Version = version, Note = "review note" })
            };
            request.Headers.Add("X-Demo-User", user);
            return await client.SendAsync(request, Ct);
        }

        using var forbidden = await Action("blair", "Resolve", item.Version);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var propose = await Action("alex", "Propose", item.Version);
        Assert.Equal(HttpStatusCode.OK, propose.StatusCode);
        var pending = await db.Breaks.AsNoTracking().SingleAsync(x => x.Id == item.Id, Ct);
        using var self = await Action("alex", "Approve", pending.Version);
        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
        using var stale = await Action("blair", "Approve", item.Version);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var approve = await Action("blair", "Approve", pending.Version);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal(BreakStatus.Resolved,
            await db.Breaks.Where(x => x.Id == item.Id).Select(x => x.Status).SingleAsync(Ct));
        Assert.Equal(new[] { "alex", "blair" }, await db.Audit.Where(x => x.Entity == "break" && x.EntityId == item.Id)
            .OrderBy(x => x.Id).Select(x => x.Actor).ToArrayAsync(Ct));
    }

    [Theory]
    [InlineData(null, BreakStatus.Open)]
    [InlineData("Operations", BreakStatus.Assigned)]
    public async Task RejectionReopensWithExistingAssignmentAndKeepsProposalInAudit(
        string? assignee, BreakStatus expectedStatus)
    {
        var item = await fixture.SeedBreakAsync();
        await using var db = fixture.Open();
        var workflow = new Workflow(db);
        var analyst = new Operator("alex", CanEdit: true, CanApprove: false);
        var reviewer = new Operator("blair", CanEdit: false, CanApprove: true);
        if (assignee is not null)
            item = await workflow.ChangeAsync(item.Id, new(BreakAction.Assign, item.Version, null, assignee), analyst, Ct);
        item = await workflow.ChangeAsync(item.Id,
            new(BreakAction.Propose, item.Version, "Adjust quantity to 15", null), analyst, Ct);
        var pendingVersion = item.Version;

        await Assert.ThrowsAsync<ConflictException>(() => workflow.ChangeAsync(item.Id,
            new(BreakAction.Resolve, pendingVersion, "Skip review", null), analyst, Ct));
        var rejected = await workflow.ChangeAsync(item.Id,
            new(BreakAction.Reject, pendingVersion, "Wrong reference", null), reviewer, Ct);
        Assert.Equal(expectedStatus, rejected.Status);
        Assert.Equal(assignee, rejected.Assignee);
        Assert.Null(rejected.ProposedBy);
        Assert.Null(rejected.Proposal);

        var events = await db.Audit.Where(x => x.Entity == "break" && x.EntityId == item.Id)
            .OrderBy(x => x.Id).ToArrayAsync(Ct);
        Assert.Equal(assignee is null ? new[] { "Propose", "Reject" } : ["Assign", "Propose", "Reject"],
            events.Select(x => x.Action));
        Assert.Equal("blair", events[^1].Actor);
        using var review = JsonDocument.Parse(events[^1].Details);
        Assert.Equal("alex", review.RootElement.GetProperty("Proposer").GetString());
        Assert.Equal("Adjust quantity to 15", review.RootElement.GetProperty("Proposal").GetString());
    }

    private async Task AddAliases(Side side, string account, string security,
        DateOnly? from = null, DateOnly? until = null, string canonicalAccount = "ACCOUNT")
    {
        await using var db = fixture.Open();
        var refs = new ReferenceData(db);
        var start = from ?? new DateOnly(2020, 1, 1);
        await refs.AddAsync(new(side, ReferenceKind.Account, account, canonicalAccount, start, until), "test", Ct);
        await refs.AddAsync(new(side, ReferenceKind.Security, security, "SECURITY", start, until), "test", Ct);
    }

    private async Task<Receipt> Ingest(string name, string source)
    {
        await using var db = fixture.Open();
        var bytes = Encoding.UTF8.GetBytes(source);
        return await new Ingestion(db).ProcessAsync(new(name, FileNotice.Digest(bytes)), bytes, Ct);
    }

}
