namespace SimSwap.Contracts;

/// <summary>Kafka topic names. Versioned so a breaking change gets a new topic.</summary>
public static class Topics
{
    /// <summary>SIM change events, keyed by MSISDN.</summary>
    public const string SimChanges = "sim-changes.v1";

    /// <summary>Events a consumer could not process after its retries.</summary>
    public static string DeadLetter(string topic, string consumerGroup) => $"{topic}.{consumerGroup}.dlt";
}
