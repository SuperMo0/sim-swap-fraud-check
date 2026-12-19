using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;

namespace SimSwap.ServiceDefaults.Messaging;

/// <summary>
/// Carries W3C Trace Context (<c>traceparent</c>, <c>tracestate</c>) and baggage in
/// Kafka record headers, so one trace runs from the producer through every consumer.
/// </summary>
public static class TraceContextPropagation
{
    private static readonly TextMapPropagator Propagator =
        new CompositeTextMapPropagator([new TraceContextPropagator(), new BaggagePropagator()]);

    public static void Inject(Activity? activity, Headers headers)
    {
        if (activity is not null)
        {
            Inject(activity.Context, headers);
        }
    }

    /// <summary>Writes <paramref name="context"/>, for when no span was started (tracing off) but a parent is known.</summary>
    public static void Inject(ActivityContext context, Headers headers)
    {
        if (context == default)
        {
            return;
        }

        Propagator.Inject(new PropagationContext(context, Baggage.Current), headers, static (carrier, key, value) =>
        {
            carrier.Remove(key);
            carrier.Add(key, Encoding.UTF8.GetBytes(value));
        });
    }

    public static PropagationContext Extract(Headers? headers) =>
        Propagator.Extract(default, headers, static (carrier, key) =>
            carrier is not null && carrier.TryGetLastBytes(key, out var value)
                ? [Encoding.UTF8.GetString(value)]
                : []);

    /// <summary>Writes the current trace context as a <c>traceparent</c> string, for storing in an outbox row.</summary>
    public static Dictionary<string, string> Capture(Activity? activity)
    {
        var carrier = new Dictionary<string, string>();
        if (activity is not null)
        {
            Propagator.Inject(new PropagationContext(activity.Context, Baggage.Current), carrier, static (c, k, v) => c[k] = v);
        }

        return carrier;
    }

    /// <summary>Reads a trace context written by <see cref="Capture"/>.</summary>
    public static PropagationContext Restore(IReadOnlyDictionary<string, string> carrier) =>
        Propagator.Extract(default, carrier, static (c, k) => c.TryGetValue(k, out var v) ? [v] : []);
}
