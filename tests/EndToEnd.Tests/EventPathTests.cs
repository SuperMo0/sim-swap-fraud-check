using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Confluent.Kafka;
using Confluent.SchemaRegistry;
using Confluent.SchemaRegistry.Serdes;
using SimSwap.Contracts;
using SimSwap.Contracts.Events.V1;
using SimSwap.ServiceDefaults.Messaging;
using SimSwap.Testing;
using Timestamp = Google.Protobuf.WellKnownTypes.Timestamp;

namespace EndToEnd.Tests;

/// <summary>Both hosts, started once for the class, joined by real Kafka.</summary>
public sealed class Hosts(PostgresFixture postgres, KafkaFixture kafka) : IAsyncLifetime
{
    public ProducerHost Producer { get; private set; } = null!;

    public SimSwapApiHost Api { get; private set; } = null!;

    public KafkaFixture Kafka => kafka;

    public async ValueTask InitializeAsync()
    {
        Producer = new ProducerHost(await postgres.CreateDatabaseAsync(), kafka);
        Api = new SimSwapApiHost(await postgres.CreateDatabaseAsync(), kafka);
        _ = Producer.Server; // start both: migrations, topics, outbox relay, consumer
        _ = Api.Server;
    }

    public async ValueTask DisposeAsync()
    {
        await Api.DisposeAsync();
        await Producer.DisposeAsync();
    }
}

/// <summary>
/// The event path end to end: a change made through the producer's admin API goes through
/// the outbox, the relay, Kafka and Schema Registry into simswap-api's store and answers.
/// </summary>
public sealed class EventPathTests(Hosts hosts) : IClassFixture<Hosts>, IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static int _nextNumber;

    private readonly ConcurrentQueue<Activity> _spans = new();
    private readonly ActivityListener _listener = new()
    {
        ShouldListenTo = source => source.Name == MessagingDiagnostics.ActivitySourceName,
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
    };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private void Listen()
    {
        _listener.ActivityStopped = _spans.Enqueue;
        ActivitySource.AddActivityListener(_listener);
    }

    public void Dispose() => _listener.Dispose();

    /// <summary>A fresh fake number per test, so tests don't see each other's events.</summary>
    private static string NewNumber() => $"+9999955{Interlocked.Increment(ref _nextNumber):D4}";

    private async Task<JsonObject> RecordChangeAsync(string msisdn, string reason)
    {
        using var producer = hosts.Producer.CreateClientWithToken();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/sim-changes")
        {
            Content = JsonContent.Create(new { msisdn, reason }),
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await producer.SendAsync(request, Cancel);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>(Cancel))!;
    }

    private async Task<DateTimeOffset?> LatestSimChangeAsync(string msisdn)
    {
        using var api = hosts.Api.CreateClientWithToken();
        using var response = await api.PostAsJsonAsync("/sim-swap/v2/retrieve-date", new { phoneNumber = msisdn }, Cancel);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>(Cancel))!;
        return body["latestSimChange"]?.GetValue<DateTimeOffset>();
    }

    private static async Task<T> EventuallyAsync<T>(Func<Task<T>> read, Func<T, bool> done, string what)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (true)
        {
            var value = await read();
            if (done(value))
            {
                return value;
            }

            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {what}; last value: {value}");
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
    }

    private static void AssertSameInstant(DateTimeOffset expected, DateTimeOffset? actual) =>
        Assert.InRange((actual!.Value - expected).Duration(), TimeSpan.Zero, TimeSpan.FromMilliseconds(1)); // Postgres keeps microseconds

    [Fact]
    public async Task A_change_recorded_at_the_operator_changes_what_the_CAMARA_API_answers()
    {
        var number = NewNumber();

        var activation = await RecordChangeAsync(number, "ACTIVATION");
        var activated = await EventuallyAsync(() => LatestSimChangeAsync(number), d => d is not null, "the activation to arrive");
        AssertSameInstant(activation["occurredAt"]!.GetValue<DateTimeOffset>(), activated);

        var swap = await RecordChangeAsync(number, "SIM_SWAP");
        var swappedAt = swap["occurredAt"]!.GetValue<DateTimeOffset>();
        var latest = await EventuallyAsync(() => LatestSimChangeAsync(number), d => d > activated, "the swap to arrive");
        AssertSameInstant(swappedAt, latest);
    }

    [Fact]
    public async Task The_consumer_span_continues_the_trace_of_the_relay_that_sent_the_event()
    {
        Listen();
        var number = NewNumber();

        var change = await RecordChangeAsync(number, "ACTIVATION");
        var eventId = change["eventId"]!.GetValue<string>();

        var send = await EventuallyAsync(
            () => Task.FromResult(_spans.FirstOrDefault(s => s.OperationName == $"send {Topics.SimChanges}"
                && (string?)s.GetTagItem("messaging.message.id") == eventId)),
            s => s is not null, "the relay's send span");
        var process = await EventuallyAsync(
            () => Task.FromResult(_spans.FirstOrDefault(s => s.OperationName == $"process {Topics.SimChanges}" && s.TraceId == send!.TraceId)),
            s => s is not null, "the consumer's process span");

        Assert.Equal(ActivityKind.Producer, send!.Kind);
        Assert.Equal(ActivityKind.Consumer, process!.Kind);
        Assert.Equal(send.SpanId, process.ParentSpanId);
    }

    [Fact]
    public async Task A_redelivered_event_changes_nothing_and_an_invalid_one_is_dead_lettered_without_blocking_the_partition()
    {
        var number = NewNumber();
        var first = new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);
        var eventId = Guid.NewGuid().ToString();

        using var registry = new CachedSchemaRegistryClient(new SchemaRegistryConfig { Url = hosts.Kafka.SchemaRegistryUrl });
        using var producer = new ProducerBuilder<string, SimChanged>(new ProducerConfig { BootstrapServers = hosts.Kafka.BootstrapServers })
            .SetValueSerializer(new ProtobufSerializer<SimChanged>(registry))
            .Build();
        SimChanged Event(string id, DateTimeOffset at) => new()
        {
            EventId = id,
            Msisdn = number,
            NewSimId = "8999955000000000001",
            OccurredAt = Timestamp.FromDateTimeOffset(at),
            Reason = ChangeReason.SimSwap,
        };
        Task Send(SimChanged e) => producer.ProduceAsync(Topics.SimChanges, new Message<string, SimChanged> { Key = number, Value = e }, Cancel);

        await Send(Event(eventId, first));
        AssertSameInstant(first, await EventuallyAsync(() => LatestSimChangeAsync(number), d => d is not null, "the first event"));

        // The same event again, but claiming a later time: a redelivery must not count. Then a
        // poison message, then a valid event behind it on the same partition (same key).
        await Send(Event(eventId, first.AddHours(5)));
        await Send(Event("not-a-uuid", first.AddHours(6)));
        var later = first.AddHours(1);
        await Send(Event(Guid.NewGuid().ToString(), later));

        AssertSameInstant(later, await EventuallyAsync(() => LatestSimChangeAsync(number), d => d > first, "the event behind the poison message"));

        using var deadLetters = new ConsumerBuilder<byte[], byte[]>(new ConsumerConfig
        {
            BootstrapServers = hosts.Kafka.BootstrapServers,
            GroupId = $"e2e-dlt-reader-{Guid.NewGuid()}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
        }).Build();
        deadLetters.Subscribe(Topics.DeadLetter(Topics.SimChanges, "simswap-api"));
        var dead = await EventuallyAsync(
            () => Task.FromResult(deadLetters.Consume(TimeSpan.FromMilliseconds(500))),
            r => r is not null && r.Message.Key is not null && Encoding.UTF8.GetString(r.Message.Key) == number,
            "the poison message on the dead-letter topic");
        string Header(string name) => Encoding.UTF8.GetString(dead.Message.Headers.GetLastBytes(name));
        Assert.Equal(Topics.SimChanges, Header("dlt.original.topic"));
        Assert.Equal("simswap-api", Header("dlt.consumer.group"));
        Assert.Equal(typeof(InvalidMessageException).FullName, Header("dlt.exception.type"));
    }
}
