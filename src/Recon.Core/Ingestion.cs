using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Recon.Core;

public sealed record AliasInput([property: JsonRequired] Side Side,
    [property: JsonRequired] ReferenceKind Kind, string Code, string Canonical,
    DateOnly From, DateOnly? Until);

public sealed class ReferenceData(ReconDb db)
{
    public async Task<Alias> AddAsync(AliasInput input, string actor, CancellationToken ct)
    {
        var code = Mapping.Code(input.Code, "code");
        var canonical = Mapping.Code(input.Canonical, "canonical");
        if (!Enum.IsDefined(input.Side) || !Enum.IsDefined(input.Kind) || input.From == default ||
            input.Until <= input.From)
            throw new InputException("Supply valid alias dates with an exclusive end after the start.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await SqlLock.AcquireAsync(db, $"alias:{input.Side}:{input.Kind}:{code}", ct);
        if (await db.Aliases.AnyAsync(x => x.Side == input.Side && x.Kind == input.Kind && x.Code == code &&
            (input.Until == null || x.From < input.Until) &&
            (x.Until == null || input.From < x.Until), ct))
            throw new ConflictException("An effective interval for this source alias overlaps.");
        var alias = new Alias
        {
            Side = input.Side,
            Kind = input.Kind,
            Code = code,
            Canonical = canonical,
            From = input.From,
            Until = input.Until
        };
        db.Aliases.Add(alias);
        await db.SaveChangesAsync(ct);
        db.Append(actor, "alias", alias.Id, "add", alias);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return alias;
    }
}

public sealed class Ingestion(ReconDb db)
{
    public async Task<Receipt> ProcessAsync(FileNotice notice, byte[] bytes, CancellationToken ct)
    {
        var (side, format) = notice.Route();
        if (bytes.Length > FileNotice.MaxBytes || !string.Equals(FileNotice.Digest(bytes), notice.Hash, StringComparison.Ordinal))
            throw new InputException("Blob size or digest differs from the notice.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await SqlLock.AcquireAsync(db, $"file:{side}:{format}:{notice.Hash}", ct);
        var existing = await db.Receipts.AsNoTracking().SingleOrDefaultAsync(
            x => x.Side == side && x.Format == format && x.Hash == notice.Hash, ct);
        if (existing is not null)
            return existing;

        var receipt = new Receipt
        {
            BlobName = notice.BlobName,
            Hash = notice.Hash,
            Side = side,
            Format = format,
            MappingVersion = Mapping.CurrentVersion
        };
        db.Receipts.Add(receipt);
        await db.SaveChangesAsync(ct);
        var aliases = (await db.Aliases.AsNoTracking().Where(x => x.Side == side).ToListAsync(ct))
            .ToLookup(x => (x.Kind, x.Code));

        string Resolve(ReferenceKind kind, string code, DateOnly date) =>
            aliases[(kind, code)].SingleOrDefault(x => x.From <= date && (x.Until == null || date < x.Until))
                ?.Canonical ?? throw new InputException($"No effective {kind} alias for {code} on {date:yyyy-MM-dd}.");

        var pending = new List<object>();
        async Task FlushAsync()
        {
            db.AddRange(pending);
            await db.SaveChangesAsync(ct);
            foreach (var entity in pending)
                db.Entry(entity).State = EntityState.Detached;
            pending.Clear();
        }

        foreach (var row in Feed.Parse(format, bytes))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (row.Error is not null)
                    throw new InputException(row.Error);
                pending.Add(Mapping.Normalize(receipt.MappingVersion, row, receipt, Resolve));
                receipt.Accepted++;
            }
            catch (InputException ex)
            {
                pending.Add(new QuarantineRow
                {
                    ReceiptId = receipt.Id,
                    Line = row.Line,
                    Raw = row.Raw,
                    Reason = ex.Message
                });
                receipt.Rejected++;
            }
            if (pending.Count == 1000)
                await FlushAsync();
        }
        await FlushAsync();
        db.Append("ingestion", "receipt", receipt.Id, "ingest", new
        {
            receipt.BlobName,
            receipt.Hash,
            receipt.MappingVersion,
            receipt.Accepted,
            receipt.Rejected
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return receipt;
    }
}
