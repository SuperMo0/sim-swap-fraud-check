using System.ComponentModel.DataAnnotations;

namespace SimEventsProducer.Outbox;

/// <summary>Relay settings, from the <c>Outbox</c> section.</summary>
public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    [Range(1, 10_000)]
    public int BatchSize { get; set; } = 100;

    /// <summary>Published rows are kept this long for audit and replay, then deleted.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>
    /// Register the event schema at publish time. On for local runs; in
    /// production schemas are registered by the delivery pipeline and this is off.
    /// </summary>
    public bool AutoRegisterSchemas { get; set; }
}
