using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace SimSwap.ServiceDefaults.Messaging;

/// <summary>Spans and metrics for Kafka publishing and consuming.</summary>
public static class MessagingDiagnostics
{
    public const string ActivitySourceName = "SimSwap.Messaging";
    public const string MeterName = "SimSwap.Messaging";

    public static ActivitySource ActivitySource { get; } = new(ActivitySourceName);

    private static readonly Meter Meter = new(MeterName);

    public static Counter<long> Consumed { get; } =
        Meter.CreateCounter<long>("simswap.messaging.consumed", "{message}", "Messages handled, by outcome.");

    public static Counter<long> DeadLettered { get; } =
        Meter.CreateCounter<long>("simswap.messaging.dead_lettered", "{message}", "Messages sent to a dead-letter topic.");

    public static Counter<long> Published { get; } =
        Meter.CreateCounter<long>("simswap.messaging.published", "{message}", "Messages published from the outbox.");

    public static Histogram<double> HandlerDuration { get; } =
        Meter.CreateHistogram<double>("simswap.messaging.handler.duration", "s", "Time to handle one message, retries included.");
}
