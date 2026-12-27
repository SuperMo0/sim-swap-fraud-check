using Microsoft.EntityFrameworkCore;

namespace SimSwapApi.Data;

public sealed class SimSwapDbContext(DbContextOptions<SimSwapDbContext> options) : DbContext(options)
{
    public DbSet<SimCard> SimCards => Set<SimCard>();

    public DbSet<ProcessedEvent> ProcessedEvents => Set<ProcessedEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Compare strings exactly, by code point: SQL Server's default collation ignores case.
        modelBuilder.UseCollation("Latin1_General_100_BIN2");

        modelBuilder.Entity<SimCard>(entity =>
        {
            entity.ToTable("sim_cards");
            entity.HasKey(e => e.Msisdn);
            entity.Property(e => e.Msisdn).HasColumnName("msisdn").HasMaxLength(16);
            entity.Property(e => e.CurrentSimId).HasColumnName("current_sim_id").HasMaxLength(32);
            entity.Property(e => e.LatestSimChange).HasColumnName("latest_sim_change");
            entity.Property(e => e.LastEventId).HasColumnName("last_event_id");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<ProcessedEvent>(entity =>
        {
            entity.ToTable("processed_events");
            entity.HasKey(e => e.EventId);
            entity.Property(e => e.EventId).HasColumnName("event_id");
            entity.Property(e => e.ProcessedAt).HasColumnName("processed_at");
            entity.HasIndex(e => e.ProcessedAt);
        });
    }
}

/// <summary>The SIM a phone number is on now, and when it got there.</summary>
public sealed class SimCard
{
    public required string Msisdn { get; init; }

    public required string CurrentSimId { get; set; }

    /// <summary>Latest SIM change, or the activation date if the number never changed SIM.</summary>
    public required DateTimeOffset LatestSimChange { get; set; }

    public required Guid LastEventId { get; set; }

    public required DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>An event id already applied, so a redelivered event changes nothing.</summary>
public sealed class ProcessedEvent
{
    public required Guid EventId { get; init; }

    public required DateTimeOffset ProcessedAt { get; init; }
}
