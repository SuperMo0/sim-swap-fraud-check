using Confluent.SchemaRegistry;
using SimSwap.Contracts;

namespace SimEventsProducer.Outbox;

/// <summary>
/// For local runs (<see cref="OutboxOptions.AutoRegisterSchemas"/>): sets BACKWARD compatibility on the event subject, so the registry refuses a
/// schema change that consumers on the previous version could not read.
/// </summary>
public sealed partial class SchemaRegistryInitializer(
    ISchemaRegistryClient schemaRegistry,
    Microsoft.Extensions.Options.IOptions<OutboxOptions> options,
    ILogger<SchemaRegistryInitializer> logger) : IHostedService
{
    public static string Subject => $"{Topics.SimChanges}-value";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.AutoRegisterSchemas)
        {
            return; // schema governance belongs to the delivery pipeline
        }

        await schemaRegistry.UpdateCompatibilityAsync(Compatibility.Backward, Subject);
        LogCompatibility(Subject, Compatibility.Backward);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Schema subject {Subject} compatibility is {Compatibility}")]
    private partial void LogCompatibility(string subject, Compatibility compatibility);
}
