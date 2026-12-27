namespace SimSwap.Testing;

/// <summary>Container images, the same ones docker-compose.yml runs.</summary>
public static class Images
{
    public const string SqlServer = "mcr.microsoft.com/mssql/server:2025-CU11-GDR1-ubuntu-22.04";
    public const string Kafka = "apache/kafka:4.1.1";
    public const string SchemaRegistry = "confluentinc/cp-schema-registry:8.1.1";
}
