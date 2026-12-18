namespace SimSwapApi.Camara;

/// <summary>Body of <c>POST /check</c> (spec schema <c>CreateCheckSimSwap</c>).</summary>
public sealed record CreateCheckSimSwap(string? PhoneNumber, int? MaxAge);

/// <summary>Body of <c>POST /retrieve-date</c> (spec schema <c>CreateSimSwapDate</c>).</summary>
public sealed record CreateSimSwapDate(string? PhoneNumber);

/// <summary>Response of <c>POST /check</c> (spec schema <c>CheckSimSwapInfo</c>).</summary>
public sealed record CheckSimSwapInfo(bool Swapped);

/// <summary>Response of <c>POST /retrieve-date</c> (spec schema <c>SimSwapInfo</c>).</summary>
public sealed record SimSwapInfo(
    DateTimeOffset? LatestSimChange,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? MonitoredPeriod);
