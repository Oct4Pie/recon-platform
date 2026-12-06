using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Recon.Core;

public enum Side { Internal, External }
public enum FileFormat { Csv, Fixed, Json, Fix }
public enum RecordKind { Trade, Position }
public enum ReferenceKind { Account, Security }
public enum BreakStatus { Open, Assigned, Escalated, PendingApproval, Resolved }

[Flags]
public enum Difference
{
    MissingInternal = 1, MissingExternal = 2, DuplicateKey = 4,
    Quantity = 8, Price = 16, Settlement = 32
}

public sealed class Receipt
{
    public long Id { get; set; }
    public required string BlobName { get; init; }
    public required string Hash { get; init; }
    public Side Side { get; init; }
    public FileFormat Format { get; init; }
    public int MappingVersion { get; init; }
    public int Accepted { get; set; }
    public int Rejected { get; set; }
    public DateTimeOffset ReceivedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class BookRecord
{
    public long Id { get; set; }
    public long ReceiptId { get; init; }
    public int Line { get; init; }
    public Side Side { get; init; }
    public RecordKind Kind { get; init; }
    public DateOnly BusinessDate { get; init; }
    public required string ExternalId { get; init; }
    public required string Account { get; init; }
    public required string Security { get; init; }
    public decimal Quantity { get; init; }
    public decimal Price { get; init; }
    public DateOnly Settlement { get; init; }
}

public sealed class QuarantineRow
{
    public long Id { get; set; }
    public long ReceiptId { get; init; }
    public int Line { get; init; }
    public required string Raw { get; init; }
    public required string Reason { get; init; }
}

public sealed class Alias
{
    public long Id { get; set; }
    public Side Side { get; init; }
    public ReferenceKind Kind { get; init; }
    public required string Code { get; init; }
    public required string Canonical { get; init; }
    public DateOnly From { get; init; }
    public DateOnly? Until { get; init; }
}

public sealed class Run
{
    public long Id { get; set; }
    public DateOnly BusinessDate { get; init; }
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateOnly? ScheduledSlot { get; init; }
    public required string Rules { get; init; }
    public int Matched { get; set; }
    public int Breaks { get; set; }
    public int InternalRows { get; set; }
    public int ExternalRows { get; set; }
}

public sealed class Break
{
    public long Id { get; set; }
    public long RunId { get; init; }
    public RecordKind Kind { get; init; }
    public required string ExternalId { get; init; }
    public required string Account { get; init; }
    public required string Security { get; init; }
    public Difference Flags { get; init; }
    public int InternalCount { get; init; }
    public int ExternalCount { get; init; }
    [JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)]
    public decimal? InternalQuantity { get; init; }
    [JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)]
    public decimal? ExternalQuantity { get; init; }
    [JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)]
    public decimal? InternalPrice { get; init; }
    [JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)]
    public decimal? ExternalPrice { get; init; }
    public DateOnly? InternalSettlement { get; init; }
    public DateOnly? ExternalSettlement { get; init; }
    public BreakStatus Status { get; set; }
    public string? Assignee { get; set; }
    public string? Proposal { get; set; }
    public string? ProposedBy { get; set; }
    public byte[] Version { get; set; } = [];
}

public sealed class AuditEvent
{
    public long Id { get; set; }
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
    public required string Actor { get; init; }
    public required string Entity { get; init; }
    public long EntityId { get; init; }
    public required string Action { get; init; }
    public required string Details { get; init; }
}

public sealed class ReconDb(DbContextOptions<ReconDb> options) : DbContext(options)
{
    public DbSet<Receipt> Receipts => Set<Receipt>();
    public DbSet<BookRecord> Records => Set<BookRecord>();
    public DbSet<Alias> Aliases => Set<Alias>();
    public DbSet<QuarantineRow> Quarantine => Set<QuarantineRow>();
    public DbSet<Run> Runs => Set<Run>();
    public DbSet<Break> Breaks => Set<Break>();
    public DbSet<AuditEvent> Audit => Set<AuditEvent>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Receipt>(b =>
        {
            b.Property(x => x.Hash).HasMaxLength(64).IsUnicode(false);
            b.Property(x => x.BlobName).HasMaxLength(512);
            b.HasIndex(x => new { x.Side, x.Format, x.Hash }).IsUnique();
        });
        model.Entity<BookRecord>(b =>
        {
            b.HasOne<Receipt>().WithMany().HasForeignKey(x => x.ReceiptId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.ReceiptId, x.Line }).IsUnique();
            b.Property(x => x.ExternalId).HasMaxLength(64);
            b.Property(x => x.Account).HasMaxLength(64);
            b.Property(x => x.Security).HasMaxLength(64);
            b.Property(x => x.Quantity).HasPrecision(19, 6);
            b.Property(x => x.Price).HasPrecision(19, 6);
            b.HasIndex(x => new { x.BusinessDate, x.Side, x.Kind, x.ExternalId, x.Account, x.Security })
                .HasDatabaseName("IX_Records_Match")
                .IncludeProperties(x => new { x.Quantity, x.Price, x.Settlement });
        });
        model.Entity<QuarantineRow>(b =>
        {
            b.HasOne<Receipt>().WithMany().HasForeignKey(x => x.ReceiptId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.ReceiptId, x.Line }).IsUnique();
            b.Property(x => x.Reason).HasMaxLength(300);
        });
        model.Entity<Alias>(b =>
        {
            b.Property(x => x.Code).HasMaxLength(64);
            b.Property(x => x.Canonical).HasMaxLength(64);
            b.HasIndex(x => new { x.Side, x.Kind, x.Code, x.From }).IsUnique();
        });
        model.Entity<Run>(b =>
        {
            b.HasIndex(x => x.ScheduledSlot).IsUnique();
            b.HasIndex(x => new { x.BusinessDate, x.Id });
        });
        model.Entity<Break>(b =>
        {
            b.HasOne<Run>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.RunId, x.Status, x.Id });
            b.Property(x => x.ExternalId).HasMaxLength(64);
            b.Property(x => x.Account).HasMaxLength(64);
            b.Property(x => x.Security).HasMaxLength(64);
            b.Property(x => x.Assignee).HasMaxLength(128);
            b.Property(x => x.ProposedBy).HasMaxLength(128);
            b.Property(x => x.Proposal).HasMaxLength(2000);
            b.Property(x => x.InternalQuantity).HasPrecision(19, 6);
            b.Property(x => x.ExternalQuantity).HasPrecision(19, 6);
            b.Property(x => x.InternalPrice).HasPrecision(19, 6);
            b.Property(x => x.ExternalPrice).HasPrecision(19, 6);
            b.Property(x => x.Version).IsRowVersion();
        });
        model.Entity<AuditEvent>(b =>
        {
            b.ToTable("Audit", t => t.HasTrigger("TR_Audit_AppendOnly"));
            b.HasIndex(x => new { x.Entity, x.EntityId, x.Id });
            b.Property(x => x.Entity).HasMaxLength(32);
            b.Property(x => x.Actor).HasMaxLength(128);
            b.Property(x => x.Action).HasMaxLength(32);
        });
    }

    public void Append(string actor, string entity, long id, string action, object details) =>
        Audit.Add(new()
        {
            Actor = actor,
            Entity = entity,
            EntityId = id,
            Action = action,
            Details = System.Text.Json.JsonSerializer.Serialize(details)
        });
}
