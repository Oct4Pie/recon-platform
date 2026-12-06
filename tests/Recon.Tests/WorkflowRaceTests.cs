using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Recon.Core;
using Xunit;

namespace Recon.Tests;

[Collection("SQL")]
public sealed class WorkflowRaceTests(SqlFixture fixture)
{
    [Fact]
    public async Task CommentCannotCommitAuditForStateChangedByAnotherOperator()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var item = await fixture.SeedBreakAsync();
        var pause = new PauseBeforeSave();
        await using var first = fixture.Open(pause);
        await using var second = fixture.Open();

        var command = new BreakCommand(BreakAction.Comment, item.Version, "Checked source", null);
        var actor = new Operator("blair", CanEdit: false, CanApprove: true);
        var pending = new Workflow(first).ChangeAsync(item.Id, command, actor, ct);
        Break resolved;
        try
        {
            await pause.Ready.Task.WaitAsync(ct);
            resolved = await new Workflow(second).ChangeAsync(item.Id,
                new(BreakAction.Resolve, item.Version, "Confirmed discrepancy", null),
                new("alex", CanEdit: true, CanApprove: false), ct);
        }
        finally
        {
            pause.Resume.TrySetResult();
        }
        await Assert.ThrowsAsync<ConflictException>(() => pending);

        await using var retry = fixture.Open();
        var updated = await new Workflow(retry).ChangeAsync(item.Id, command with { Version = resolved.Version }, actor, ct);
        Assert.Equal(BreakStatus.Resolved, updated.Status);
        Assert.False(resolved.Version.SequenceEqual(updated.Version));
        var events = await retry.Audit.Where(x => x.Entity == "break" && x.EntityId == item.Id)
            .OrderBy(x => x.Id).Select(x => x.Action).ToArrayAsync(ct);
        Assert.Equal(["Resolve", "Comment"], events);
    }

    private sealed class PauseBeforeSave : SaveChangesInterceptor
    {
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Ready.TrySetResult();
            await Resume.Task.WaitAsync(cancellationToken);
            return result;
        }
    }
}
