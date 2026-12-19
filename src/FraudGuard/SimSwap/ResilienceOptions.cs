using System.ComponentModel.DataAnnotations;

namespace FraudGuard.SimSwap;

/// <summary>Limits for calls to the SIM Swap API, from <c>SimSwapApi:Resilience</c>. Sign-in waits on these.</summary>
public sealed class ResilienceOptions
{
    /// <summary>Longest the whole check may take, retries included.</summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(4);

    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(1);

    [Range(0, 5)]
    public int MaxRetries { get; set; } = 2;

    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>How long the circuit stays open after too many failures; calls fail at once meanwhile.</summary>
    public TimeSpan BreakDuration { get; set; } = TimeSpan.FromSeconds(15);

    [Range(2, 1000)]
    public int MinimumThroughput { get; set; } = 10;
}
