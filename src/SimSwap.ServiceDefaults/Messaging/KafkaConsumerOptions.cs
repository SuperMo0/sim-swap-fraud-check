using System.ComponentModel.DataAnnotations;

namespace SimSwap.ServiceDefaults.Messaging;

/// <summary>Settings for one consumer worker.</summary>
public sealed class KafkaConsumerOptions
{
    [Required]
    public string Topic { get; set; } = string.Empty;

    [Required]
    public string GroupId { get; set; } = string.Empty;

    /// <summary>Attempts per message, the first one included, before it goes to the dead-letter topic.</summary>
    [Range(1, 100)]
    public int MaxAttempts { get; set; } = 5;

    public TimeSpan InitialBackoff { get; set; } = TimeSpan.FromMilliseconds(200);

    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromSeconds(10);

    public string DeadLetterTopic => SimSwap.Contracts.Topics.DeadLetter(Topic, GroupId);
}
