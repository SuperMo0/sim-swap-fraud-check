using Microsoft.Extensions.Compliance.Classification;

namespace SimSwap.ServiceDefaults.Redaction;

/// <summary>Data classes that must never reach logs or traces in clear text.</summary>
public static class DataTaxonomy
{
    public const string Name = "SimSwap";

    /// <summary>A subscriber's phone number (MSISDN). Personal data under GDPR and most telecom rules.</summary>
    public static DataClassification PhoneNumber { get; } = new(Name, nameof(PhoneNumber));
}

/// <summary>Marks a log parameter or property as a phone number, so the logger masks it.</summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.Field)]
public sealed class PhoneNumberDataAttribute : DataClassificationAttribute
{
    public PhoneNumberDataAttribute() : base(DataTaxonomy.PhoneNumber) { }
}
