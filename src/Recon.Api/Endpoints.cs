using System.Globalization;
using System.Security.Claims;
using System.Text;
using Azure.Storage.Blobs;
using Microsoft.EntityFrameworkCore;
using Recon.Core;

namespace Recon.Api;

public sealed record RunInput(DateOnly BusinessDate, MatchRules? Rules);

public static class Endpoints
{
    public static void MapReconEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization("Operator");

        api.MapPost("/files", UploadAsync).RequireAuthorization("Write");
        api.MapGet("/receipts", (ReconDb db, long? before, CancellationToken ct) =>
            db.Receipts.AsNoTracking().Where(x => before == null || x.Id < before)
                .OrderByDescending(x => x.Id).Take(100).ToListAsync(ct));
        api.MapGet("/receipts/{id:long}/quarantine", QuarantineAsync);
        api.MapGet("/aliases", (ReconDb db, long? after, CancellationToken ct) =>
            db.Aliases.AsNoTracking().Where(x => x.Id > (after ?? 0)).OrderBy(x => x.Id).Take(100).ToListAsync(ct))
            .RequireAuthorization("Admin");
        api.MapPost("/aliases", async (AliasInput input, ReferenceData refs, ClaimsPrincipal user, CancellationToken ct) =>
            Results.Ok(await refs.AddAsync(input, Identity.Actor(user), ct))).RequireAuthorization("Admin");

        api.MapPost("/runs", async (RunInput input, Reconciliation engine, ClaimsPrincipal user, CancellationToken ct) =>
            Results.Ok(await engine.RunAsync(input.BusinessDate, input.Rules ?? new(), Identity.Actor(user), ct)))
            .RequireAuthorization("Write");
        api.MapGet("/runs", (ReconDb db, DateOnly? date, long? before, CancellationToken ct) =>
            db.Runs.AsNoTracking().Where(x => (date == null || x.BusinessDate == date) &&
                (before == null || x.Id < before))
                .OrderByDescending(x => x.Id).Take(100).ToListAsync(ct));
        api.MapGet("/runs/{id:long}/breaks", (long id, BreakStatus? status, long? after, ReconDb db, CancellationToken ct) =>
            Breaks(db, id, status, after).Take(100).ToListAsync(ct));
        api.MapGet("/breaks/{id:long}", async (long id, ReconDb db, CancellationToken ct) =>
            await db.Breaks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) is { } item
                ? Results.Ok(item) : Results.NotFound());
        api.MapPost("/breaks/{id:long}/actions", async (long id, BreakCommand command,
            Workflow workflow, ClaimsPrincipal user, CancellationToken ct) =>
            Results.Ok(await workflow.ChangeAsync(id, command, Identity.Operator(user), ct)));
        api.MapGet("/audit", (string entity, long id, long? before, ReconDb db, CancellationToken ct) =>
            db.Audit.AsNoTracking().Where(x => x.Entity == entity && x.EntityId == id &&
                (before == null || x.Id < before))
                .OrderByDescending(x => x.Id).Take(100).ToListAsync(ct));
        api.MapGet("/reports/daily", DailyReportAsync);
        api.MapGet("/runs/{id:long}/export", ExportAsync);
    }

    private static async Task<IResult> QuarantineAsync(long id, long? after, ReconDb db, CancellationToken ct)
    {
        const int previewLength = 4096;
        var rows = await db.Quarantine.AsNoTracking().Where(x => x.ReceiptId == id && x.Id > (after ?? 0))
            .OrderBy(x => x.Id).Take(100)
            .Select(x => new { x.Id, x.ReceiptId, x.Line, x.Reason, Raw = x.Raw.Substring(0, previewLength + 1) })
            .ToListAsync(ct);
        return Results.Ok(rows.Select(x => new
        {
            x.Id,
            x.ReceiptId,
            x.Line,
            x.Reason,
            Raw = x.Raw.Length <= previewLength ? x.Raw :
                x.Raw[..(char.IsHighSurrogate(x.Raw[previewLength - 1]) ? previewLength - 1 : previewLength)],
            RawTruncated = x.Raw.Length > previewLength
        }));
    }

    private static async Task<IResult> UploadAsync(string name, HttpRequest request,
        BlobServiceClient storage, CancellationToken ct)
    {
        var proposed = new FileNotice(name, "");
        var (side, _) = proposed.Route();
        if (request.ContentLength > FileNotice.MaxBytes)
            throw new InputException("File exceeds the 8 MiB inbox limit.");
        var content = await FileNotice.ReadAsync(request.Body, ct);
        var blobName = $"{side.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}{Path.GetExtension(name).ToLowerInvariant()}";
        var blob = storage.GetBlobContainerClient(FileNotice.Container).GetBlobClient(blobName);
        await blob.UploadAsync(BinaryData.FromBytes(content), overwrite: false, cancellationToken: ct);
        return Results.Accepted(value: new { blobName, hash = FileNotice.Digest(content) });
    }

    private static IQueryable<Break> Breaks(ReconDb db, long run, BreakStatus? status = null, long? after = null) =>
        db.Breaks.AsNoTracking().Where(x => x.RunId == run && (status == null || x.Status == status) &&
            x.Id > (after ?? 0)).OrderBy(x => x.Id);

    private static async Task<IResult> DailyReportAsync(DateOnly date, ReconDb db, CancellationToken ct)
    {
        var run = await db.Runs.AsNoTracking().Where(x => x.BusinessDate == date)
            .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        if (run is null)
            return Results.NotFound();
        var statuses = await Breaks(db, run.Id).GroupBy(x => x.Status)
            .Select(group => new { status = group.Key, count = group.Count() }).ToListAsync(ct);
        var differences = await Breaks(db, run.Id).GroupBy(x => x.Flags)
            .Select(group => new { flags = group.Key, count = group.Count() }).ToListAsync(ct);
        return Results.Ok(new { run, statuses, differences });
    }

    private static async Task<IResult> ExportAsync(long id, ReconDb db, CancellationToken ct)
    {
        if (!await db.Runs.AnyAsync(x => x.Id == id, ct))
            return Results.NotFound();
        return Results.Stream(async output =>
        {
            await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
            await writer.WriteLineAsync("Id,Kind,ExternalId,Account,Security,Differences,Status,Assignee,InternalCount,ExternalCount,InternalQuantity,ExternalQuantity,InternalPrice,ExternalPrice,InternalSettlement,ExternalSettlement".AsMemory(), ct);
            await foreach (var item in Breaks(db, id).AsAsyncEnumerable().WithCancellation(ct))
            {
                string line = string.Join(',', item.Id, item.Kind, Cell(item.ExternalId), Cell(item.Account),
                    Cell(item.Security), Cell(item.Flags.ToString()), item.Status, Cell(item.Assignee),
                    item.InternalCount, item.ExternalCount, Number(item.InternalQuantity), Number(item.ExternalQuantity),
                    Number(item.InternalPrice), Number(item.ExternalPrice),
                    item.InternalSettlement?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), item.ExternalSettlement?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                await writer.WriteLineAsync(line.AsMemory(), ct);
            }
        }, "text/csv; charset=utf-8", $"run-{id}.csv");
    }

    private static string Number(decimal? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static string Cell(string? value)
    {
        value ??= "";
        if (value.TrimStart() is [('=' or '+' or '-' or '@'), ..] || value.StartsWith('\t') ||
            value.StartsWith('\r') || value.StartsWith('\n'))
            value = "'" + value;
        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
