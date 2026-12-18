namespace SimSwap.ServiceDefaults.Messaging;

/// <summary>Handles one consumed message. Implementations must be idempotent: Kafka delivers at least once.</summary>
public interface IMessageHandler<in TMessage>
{
    Task HandleAsync(TMessage message, MessageContext context, CancellationToken cancellationToken);
}

/// <summary>Where a message came from.</summary>
public sealed record MessageContext(string Topic, int Partition, long Offset, string? Key, DateTimeOffset Timestamp);

/// <summary>
/// The message can never be handled (it breaks a business rule), so retrying is
/// pointless. The consumer sends it straight to the dead-letter topic.
/// </summary>
public sealed class InvalidMessageException(string message) : Exception(message);
