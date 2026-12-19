using System.ComponentModel.DataAnnotations;

namespace SimEventsProducer.Outbox;

/// <summary>Relay settings, from the <c>Outbox</c> section.</summary>
public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    [Range(1, 10_000)]
    public int BatchSize { get; set; } = 100;

    /// <summary>Longest wait between relay passes while Kafka keeps failing (backoff doubles up to this).</summary>
    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Published rows are kept this long for audit and replay, then deleted.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>
    /// Register the event schema and set the subject's compatibility at startup and
    /// publish time. On for local runs. In production the delivery pipeline registers
    /// schemas, this is off, and publishing fails for a schema the registry does not have.
    /// </summary>
    public bool AutoRegisterSchemas { get; set; }
}
