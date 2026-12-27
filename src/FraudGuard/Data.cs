using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FraudGuard;

public sealed class FraudGuardDbContext(DbContextOptions<FraudGuardDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<Session> Sessions => Set<Session>();

    public DbSet<ProcessedEvent> ProcessedEvents => Set<ProcessedEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Compare strings by code point: SQL Server's default collation ignores case.
        modelBuilder.UseCollation("Latin1_General_100_BIN2");

        modelBuilder.Entity<Account>(entity =>
        {
            entity.ToTable("accounts");
            entity.HasKey(e => e.PhoneNumber);
            entity.Property(e => e.PhoneNumber).HasColumnName("phone_number").HasMaxLength(16);
            entity.Property(e => e.DisplayName).HasColumnName("display_name").HasMaxLength(100);
            entity.Property(e => e.PasswordHash).HasColumnName("password_hash").HasMaxLength(200);
            entity.Property(e => e.SimChangedAt).HasColumnName("sim_changed_at");
        });

        modelBuilder.Entity<Session>(entity =>
        {
            entity.ToTable("sessions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.PhoneNumber).HasColumnName("phone_number").HasMaxLength(16);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.ExpiresAt).HasColumnName("expires_at");
            entity.Property(e => e.RevokedAt).HasColumnName("revoked_at");
            entity.Property(e => e.RevokedReason).HasColumnName("revoked_reason").HasMaxLength(50);
            entity.HasIndex(e => e.PhoneNumber).HasFilter("revoked_at IS NULL");
        });

        modelBuilder.Entity<ProcessedEvent>(entity =>
        {
            entity.ToTable("processed_events");
            entity.HasKey(e => e.EventId);
            entity.Property(e => e.EventId).HasColumnName("event_id");
            entity.Property(e => e.ProcessedAt).HasColumnName("processed_at");
        });
    }
}

/// <summary>A bank customer, identified by the phone number used for sign-in.</summary>
public sealed class Account
{
    public required string PhoneNumber { get; init; }

    public required string DisplayName { get; init; }

    /// <summary>ASP.NET Core Identity's password hash (PBKDF2 with a per-password salt).</summary>
    public string PasswordHash { get; set; } = string.Empty;

    /// <summary>
    /// The latest move of the number to a new SIM that an event told this service about, at most the
    /// time the event was handled. Null if no event did.
    /// </summary>
    public DateTimeOffset? SimChangedAt { get; set; }
}

/// <summary>A signed-in browser. Revoked when the account's SIM changes.</summary>
public sealed class Session
{
    public required Guid Id { get; init; }

    public required string PhoneNumber { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }

    public DateTimeOffset? RevokedAt { get; set; }

    public string? RevokedReason { get; set; }

    /// <summary><see cref="RevokedReason"/> when the number moved to a new SIM.</summary>
    public const string RevokedBySimChange = "sim-change";

    /// <summary><see cref="RevokedReason"/> when the customer signed out.</summary>
    public const string RevokedBySignOut = "sign-out";
}

public sealed class ProcessedEvent
{
    public required Guid EventId { get; init; }

    public required DateTimeOffset ProcessedAt { get; init; }
}

internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<FraudGuardDbContext>
{
    public FraudGuardDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<FraudGuardDbContext>().UseSqlServer("Server=localhost;Database=design_time").Options);
}
