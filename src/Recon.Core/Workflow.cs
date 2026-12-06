using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Recon.Core;

public sealed record Operator(string Id, bool CanEdit, bool CanApprove);
public enum BreakAction { Assign, Comment, Escalate, Resolve, Propose, Approve, Reject }
public sealed record BreakCommand([property: JsonRequired] BreakAction Action, byte[] Version, string? Note, string? Assignee);

public sealed class Workflow(ReconDb db)
{
    public async Task<Break> ChangeAsync(long id, BreakCommand command, Operator actor, CancellationToken ct)
    {
        if (!Enum.IsDefined(command.Action))
            throw new InputException("Unknown workflow action.");
        var approval = command.Action is BreakAction.Approve or BreakAction.Reject;
        if (approval ? !actor.CanApprove : !actor.CanEdit && !(actor.CanApprove && command.Action == BreakAction.Comment))
            throw new ForbiddenException("This role cannot perform that action.");

        var item = await db.Breaks.SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new MissingException("Break not found.");
        if (command.Version is not { Length: 8 } || !item.Version.SequenceEqual(command.Version))
            throw new ConflictException("The break changed. Reload it and retry.");

        var note = command.Note?.Trim();
        if (note?.Length > 2000)
            throw new InputException("Notes must be at most 2,000 characters.");
        if (command.Action != BreakAction.Assign && string.IsNullOrEmpty(note))
            throw new InputException("Enter a note explaining the action.");

        var previous = item.Status;
        var proposal = item.Proposal;
        var proposer = item.ProposedBy;
        if (approval)
        {
            if (item.Status != BreakStatus.PendingApproval)
                throw new ConflictException("There is no adjustment awaiting review.");
            if (string.Equals(actor.Id, item.ProposedBy, StringComparison.OrdinalIgnoreCase))
                throw new ForbiddenException("Another operator must review your adjustment.");
        }
        else if (command.Action != BreakAction.Comment &&
            item.Status is BreakStatus.PendingApproval or BreakStatus.Resolved)
            throw new ConflictException("This break is awaiting review or has already been resolved.");

        switch (command.Action)
        {
            case BreakAction.Assign:
                var assignee = command.Assignee?.Trim();
                if (string.IsNullOrEmpty(assignee) || assignee.Length > 128)
                    throw new InputException("Enter an assignee of 1–128 characters.");
                item.Assignee = assignee;
                item.Status = BreakStatus.Assigned;
                break;
            case BreakAction.Escalate:
                item.Status = BreakStatus.Escalated;
                break;
            case BreakAction.Resolve:
                item.Status = BreakStatus.Resolved;
                break;
            case BreakAction.Propose:
                item.Proposal = note;
                item.ProposedBy = actor.Id;
                item.Status = BreakStatus.PendingApproval;
                break;
            case BreakAction.Approve:
                item.Status = BreakStatus.Resolved;
                break;
            case BreakAction.Reject:
                item.Status = item.Assignee is null ? BreakStatus.Open : BreakStatus.Assigned;
                item.Proposal = null;
                item.ProposedBy = null;
                break;
        }
        // Every audit event describes the state we read, including comments and repeated assignments.
        // Force a rowversion-checked update even when the action did not change any values.
        db.Entry(item).Property(x => x.Status).IsModified = true;
        db.Append(actor.Id, "break", id, command.Action.ToString(), new
        {
            Previous = previous.ToString(),
            Status = item.Status.ToString(),
            item.Assignee,
            Note = note,
            Proposal = proposal,
            Proposer = proposer
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("The break changed. Reload it and retry.");
        }
        return item;
    }
}
