using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using SimSwap.Testing;

namespace SimSwapApi.Tests;

/// <summary>The OpenAPI document is generated from code; it must describe the same operations as the CAMARA spec.</summary>
public sealed class OpenApiTests(PostgresFixture postgres)
{
    [Fact]
    public async Task The_generated_document_has_the_spec_operations_at_the_spec_paths()
    {
        var spec = new CamaraSpec(Path.Combine(AppContext.BaseDirectory, "spec", "sim-swap.yaml"));
        await using var factory = new SimSwapApiFactory(await postgres.CreateDatabaseAsync(), new FakeTimeProvider());
        using var client = factory.CreateClient();

        var document = JsonNode.Parse(await client.GetStringAsync("/openapi/v2.json", TestContext.Current.CancellationToken))!;

        var generated = document["paths"]!.AsObject().ToDictionary(
            p => p.Key,
            p => p.Value!["post"]!["operationId"]!.GetValue<string>());
        Assert.Equal(spec.OperationIds.OrderBy(p => p.Key), generated.OrderBy(p => p.Key));
        Assert.Equal(spec.Version, document["info"]!["version"]!.GetValue<string>());
        Assert.Equal("/sim-swap/v2", document["servers"]![0]!["url"]!.GetValue<string>());
    }
}
