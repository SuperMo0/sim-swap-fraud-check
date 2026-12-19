using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using SimEventsProducer.Network;
using SimSwap.Contracts.Events.V1;

namespace SimEventsProducer.Api;

/// <summary>Body of <c>POST /v1/sim-changes</c>, validated by ASP.NET Core's built-in validation.</summary>
public sealed record CreateSimChange(
    [Required, RegularExpression(@"^\+[1-9][0-9]{4,14}$", ErrorMessage = "msisdn must be an E.164 phone number, for example +99999990001.")]
    string Msisdn,
    [Required]
    SimChangeReason? Reason,
    [RegularExpression(@"^89[0-9]{17,18}$", ErrorMessage = "newSimId must be an ICCID: 19 or 20 digits starting with 89.")]
    string? NewSimId) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (NewSimId is { Length: >= 19 } && NewSimId.All(char.IsAsciiDigit) && !Iccid.IsValid(NewSimId))
        {
            yield return new ValidationResult("newSimId has a wrong check digit.", [nameof(NewSimId)]);
        }
    }
}

/// <summary>Why the number moved to a SIM. One mapping to the event schema, in <see cref="SimChangeReasons"/>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SimChangeReason>))]
public enum SimChangeReason
{
    [JsonStringEnumMemberName("SIM_SWAP")] SimSwap,
    [JsonStringEnumMemberName("ACTIVATION")] Activation,
    [JsonStringEnumMemberName("PORT_IN")] PortIn,
}

[JsonConverter(typeof(JsonStringEnumConverter<PublishingStatus>))]
public enum PublishingStatus
{
    /// <summary>Recorded; its event is waiting in the outbox.</summary>
    [JsonStringEnumMemberName("pending")] Pending,

    /// <summary>Its event is on Kafka.</summary>
    [JsonStringEnumMemberName("published")] Published,
}

/// <summary>A recorded SIM change, and whether its event has reached Kafka yet.</summary>
public sealed record SimChangeResource(
    Guid EventId,
    string Msisdn,
    string? OldSimId,
    string NewSimId,
    DateTimeOffset OccurredAt,
    SimChangeReason Reason,
    PublishingStatus Status)
{
    public static SimChangeResource From(SimChanged change, PublishingStatus status) => new(
        Guid.Parse(change.EventId),
        change.Msisdn,
        change.OldSimId.Length == 0 ? null : change.OldSimId,
        change.NewSimId,
        change.OccurredAt.ToDateTimeOffset(),
        SimChangeReasons.FromEvent(change.Reason),
        status);
}

/// <summary>The one mapping between the API's reasons and the event schema's.</summary>
public static class SimChangeReasons
{
    public static ChangeReason ToEvent(SimChangeReason reason) => reason switch
    {
        SimChangeReason.SimSwap => ChangeReason.SimSwap,
        SimChangeReason.Activation => ChangeReason.Activation,
        SimChangeReason.PortIn => ChangeReason.PortIn,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };

    public static SimChangeReason FromEvent(ChangeReason reason) => reason switch
    {
        ChangeReason.SimSwap => SimChangeReason.SimSwap,
        ChangeReason.Activation => SimChangeReason.Activation,
        ChangeReason.PortIn => SimChangeReason.PortIn,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };
}
