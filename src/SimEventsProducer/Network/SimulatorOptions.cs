using System.ComponentModel.DataAnnotations;

namespace SimEventsProducer.Network;

/// <summary>Network simulator settings, from the <c>Simulator</c> section.</summary>
public sealed class SimulatorOptions
{
    public const string SectionName = "Simulator";

    public bool Enabled { get; set; }

    /// <summary>Time between random SIM swaps.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Numbers to activate on first start, <c>+9999999XXXX</c> from 0001 up. Country code 999 is unassigned.</summary>
    [Range(0, 9999)]
    public int Subscribers { get; set; } = 50;

    /// <summary>
    /// Numbers the random swaps leave alone, so the bank's demo accounts keep a
    /// known history. Seeding gives each one a fixed past, see <see cref="NetworkSimulator"/>.
    /// </summary>
    public string[] DemoNumbers { get; set; } = [];
}
