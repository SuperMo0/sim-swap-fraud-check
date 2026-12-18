using Confluent.SchemaRegistry;
using Google.Protobuf;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace SimSwap.ServiceDefaults.Messaging;

public static class MessagingServiceCollectionExtensions
{
    /// <summary>Kafka options, the schema registry client and the topic initializer.</summary>
    public static IHostApplicationBuilder AddKafka(this IHostApplicationBuilder builder)
    {
        builder.Services.AddOptions<KafkaOptions>()
            .Bind(builder.Configuration.GetSection(KafkaOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        builder.Services.AddSingleton<ISchemaRegistryClient>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<KafkaOptions>>().Value;
            return new CachedSchemaRegistryClient(new SchemaRegistryConfig { Url = options.SchemaRegistryUrl });
        });

        // Topic creation must finish before workers start, so it is registered first.
        builder.Services.AddHostedService<KafkaTopicInitializer>();

        builder.Services.AddHealthChecks().AddCheck<KafkaHealthCheck>("kafka", tags: [Extensions.ReadyTag]);
        return builder;
    }

    /// <summary>
    /// Adds a consumer worker for <typeparamref name="TMessage"/>, configured from
    /// <c>Kafka:Consumers:{TMessage}</c>, and creates its topic and dead-letter topic when allowed.
    /// </summary>
    public static IHostApplicationBuilder AddKafkaConsumer<TMessage, THandler>(this IHostApplicationBuilder builder)
        where TMessage : class, IMessage<TMessage>, new()
        where THandler : class, IMessageHandler<TMessage>
    {
        var name = typeof(TMessage).Name;
        var section = builder.Configuration.GetSection($"{KafkaOptions.SectionName}:Consumers:{name}");
        builder.Services.AddOptions<KafkaConsumerOptions>(name)
            .Bind(section)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        var consumer = section.Get<KafkaConsumerOptions>() ?? new KafkaConsumerOptions();
        builder.Services.AddSingleton(new KafkaTopic(consumer.Topic));
        builder.Services.AddSingleton(new KafkaTopic(consumer.DeadLetterTopic));

        builder.Services.AddScoped<IMessageHandler<TMessage>, THandler>();
        builder.Services.AddHostedService<KafkaConsumerWorker<TMessage>>();
        return builder;
    }
}
