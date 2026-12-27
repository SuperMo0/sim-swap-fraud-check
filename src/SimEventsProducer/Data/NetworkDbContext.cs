using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace SimEventsProducer.Data;

/// <summary>The simulated network's own state, its outbox and its idempotency records, in one database.</summary>
public sealed class NetworkDbContext(DbContextOptions<NetworkDbContext> options) : DbContext(options)
{
    /// <summary>Dictionaries are stored as JSON text. Nothing queries inside them.</summary>
    private static readonly ValueConverter<Dictionary<string, string>, string> DictionaryAsJson = new(
        value => JsonSerializer.Serialize(value, JsonSerializerOptions.Default),
        json => JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonSerializerOptions.Default)!);

    /// <summary>Lets EF Core notice a change inside a dictionary, not only a new one.</summary>
    private static readonly ValueComparer<Dictionary<string, string>> SameEntries = new(
        (a, b) => ReferenceEquals(a, b) || (a != null && b != null && a.Count == b.Count && !a.Except(b).Any()),
        value => value.Count,
        value => new Dictionary<string, string>(value));

    public DbSet<Subscriber> Subscribers => Set<Subscriber>();

    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Compare strings by code point: SQL Server's default collation ignores case.
        modelBuilder.UseCollation("Latin1_General_100_BIN2");

        modelBuilder.Entity<Subscriber>(entity =>
        {
            entity.ToTable("subscribers");
            entity.HasKey(e => e.Msisdn);
            entity.Property(e => e.Msisdn).HasColumnName("msisdn").HasMaxLength(16);
            entity.Property(e => e.SimId).HasColumnName("sim_id").HasMaxLength(32);
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            entity.Property(e => e.Version).HasColumnName("version").IsConcurrencyToken();
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.ToTable("outbox");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id").UseIdentityColumn();
            entity.Property(e => e.EventId).HasColumnName("event_id");
            entity.HasIndex(e => e.EventId).IsUnique();
            entity.Property(e => e.Topic).HasColumnName("topic").HasMaxLength(255);
            entity.Property(e => e.Key).HasColumnName("key").HasMaxLength(255);
            entity.Property(e => e.Payload).HasColumnName("payload");
            entity.Property(e => e.TraceContext).HasColumnName("trace_context").HasConversion(DictionaryAsJson, SameEntries);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.PublishedAt).HasColumnName("published_at");
            entity.Property(e => e.ParkedAt).HasColumnName("parked_at");
            entity.Property(e => e.Attempts).HasColumnName("attempts");
            entity.Property(e => e.LastError).HasColumnName("last_error").HasMaxLength(1000);
            // The relay only ever reads rows still to publish, in id order.
            entity.HasIndex(e => e.Id).HasFilter("published_at IS NULL AND parked_at IS NULL").HasDatabaseName("ix_outbox_pending");
        });

        modelBuilder.Entity<IdempotencyRecord>(entity =>
        {
            entity.ToTable("idempotency_keys");
            // Not clustered: two 255-character columns pass the 900-byte limit of a clustered key.
            entity.HasKey(e => new { e.ClientId, e.Key }).IsClustered(false);
            entity.Property(e => e.ClientId).HasColumnName("client_id").HasMaxLength(255);
            entity.Property(e => e.Key).HasColumnName("key").HasMaxLength(255);
            entity.Property(e => e.RequestHash).HasColumnName("request_hash").HasMaxLength(64);
            entity.Property(e => e.StatusCode).HasColumnName("status_code");
            entity.Property(e => e.ResponseBody).HasColumnName("response_body");
            entity.Property(e => e.ResponseHeaders).HasColumnName("response_headers").HasConversion(DictionaryAsJson, SameEntries);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.ExpiresAt).HasColumnName("expires_at");
            entity.HasIndex(e => e.ExpiresAt);
        });
    }
}

/// <summary>A phone number and the SIM it is on.</summary>
public sealed class Subscriber
{
    public required string Msisdn { get; init; }

    public required string SimId { get; set; }

    public required DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Optimistic concurrency: two changes to one number cannot both win.</summary>
    public int Version { get; set; }
}

/// <summary>An event written in the same transaction as the change it describes, published later by the relay.</summary>
public sealed class OutboxMessage
{
    public long Id { get; init; }

    public required Guid EventId { get; init; }

    public required string Topic { get; init; }

    public required string Key { get; init; }

    /// <summary>The Protobuf message, without Schema Registry framing (added when publishing).</summary>
    public required byte[] Payload { get; init; }

    /// <summary>W3C Trace Context of the request that made the change, so the trace continues into Kafka.</summary>
    public required Dictionary<string, string> TraceContext { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? PublishedAt { get; set; }

    /// <summary>
    /// Set when the row can never be published (its payload does not serialize).
    /// Parked rows are skipped so they cannot block the rest; an operator looks at them.
    /// </summary>
    public DateTimeOffset? ParkedAt { get; set; }

    public int Attempts { get; set; }

    /// <summary>Exception type and Kafka error code of the last failed attempt; never a message text.</summary>
    public string? LastError { get; set; }
}

/// <summary>A stored response for an Idempotency-Key, so a retried request gets the same answer.</summary>
public sealed class IdempotencyRecord
{
    public required string ClientId { get; init; }

    public required string Key { get; init; }

    /// <summary>SHA-256 of the request body: the same key with another body is refused.</summary>
    public required string RequestHash { get; init; }

    public int StatusCode { get; set; }

    public string ResponseBody { get; set; } = string.Empty;

    public Dictionary<string, string> ResponseHeaders { get; set; } = [];

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }
}
