using System.ComponentModel.DataAnnotations;

namespace SimSwapApi;

/// <summary>Operator policy, from the <c>SimSwap</c> section.</summary>
public sealed class SimSwapOptions
{
    public const string SectionName = "SimSwap";

    /// <summary>
    /// How far back SIM changes may be disclosed, in hours. Local regulation sets
    /// this; the spec allows at most 2400. A whole number of days.
    /// </summary>
    [Range(24, 2400)]
    public int MonitoredPeriodHours { get; set; } = 2400;
}
