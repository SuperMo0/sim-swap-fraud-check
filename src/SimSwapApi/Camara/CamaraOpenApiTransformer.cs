using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace SimSwapApi.Camara;

/// <summary>
/// Shapes the generated document like the CAMARA one: version 2.2.0, the
/// <c>/sim-swap/v2</c> prefix in <c>servers</c>, and operation paths
/// <c>/check</c> and <c>/retrieve-date</c> with no version parameter.
/// </summary>
internal sealed class CamaraOpenApiTransformer : IOpenApiDocumentTransformer
{
    private const string Prefix = "/sim-swap/v{version}";

    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Info.Title = "SIM Swap";
        document.Info.Version = "2.2.0";
        document.Info.Description = "CAMARA SIM Swap API, answered from SIM change events.";
        document.Servers = [new OpenApiServer { Url = "/sim-swap/v2" }];

        var paths = new OpenApiPaths();
        foreach (var (path, item) in document.Paths)
        {
            if (!path.StartsWith(Prefix, StringComparison.Ordinal))
            {
                paths.Add(path, item);
                continue;
            }

            foreach (var operation in item.Operations?.Values.AsEnumerable() ?? [])
            {
                operation.Parameters = operation.Parameters?.Where(p => p.Name != "version").ToList();
            }

            paths.Add(path[Prefix.Length..], item);
        }

        document.Paths = paths;
        return Task.CompletedTask;
    }
}
