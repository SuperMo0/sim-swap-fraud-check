namespace SimSwap.Testing;

/// <summary>Container images, the same ones docker-compose.yml runs.</summary>
public static class Images
{
    public const string Postgres = "postgres:18-alpine";
    public const string Kafka = "apache/kafka:4.1.1";
    public const string SchemaRegistry = "confluentinc/cp-schema-registry:8.1.1";
}
