using Confluent.SchemaRegistry;
using SimSwap.Contracts;

namespace SimEventsProducer.Outbox;

/// <summary>
/// Sets BACKWARD compatibility on the event subject, so the registry refuses a
/// schema change that consumers on the previous version could not read.
/// </summary>
public sealed partial class SchemaRegistryInitializer(
    ISchemaRegistryClient schemaRegistry,
    ILogger<SchemaRegistryInitializer> logger) : IHostedService
{
    public static string Subject => $"{Topics.SimChanges}-value";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await schemaRegistry.UpdateCompatibilityAsync(Compatibility.Backward, Subject);
        LogCompatibility(Subject, Compatibility.Backward);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Schema subject {Subject} compatibility is {Compatibility}")]
    private partial void LogCompatibility(string subject, Compatibility compatibility);
}
