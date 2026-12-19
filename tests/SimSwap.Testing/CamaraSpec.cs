using System.Globalization;
using System.Text.Json.Nodes;
using Json.Schema;
using YamlDotNet.RepresentationModel;

namespace SimSwap.Testing;

/// <summary>
/// Validates response bodies against the official CAMARA OpenAPI document, so
/// the contract tests compare the service with the spec, not with itself.
/// OpenAPI 3.0 schemas are turned into JSON Schema 2020-12 on load
/// (<c>nullable: true</c> becomes a <c>"null"</c> type, component refs become <c>$defs</c>).
/// </summary>
public sealed class CamaraSpec
{
    private readonly JsonObject _spec;
    private readonly JsonObject _defs;

    public CamaraSpec(string path)
    {
        var yaml = new YamlStream();
        using (var reader = File.OpenText(path))
        {
            yaml.Load(reader);
        }

        _spec = (JsonObject)ToJson(yaml.Documents[0].RootNode)!;
        _defs = (JsonObject)ConvertSchema(_spec["components"]!["schemas"]!.DeepClone())!;
    }

    public string Version => _spec["info"]!["version"]!.GetValue<string>();

    /// <summary>Operation ids, by path, in the spec.</summary>
    public IReadOnlyDictionary<string, string> OperationIds =>
        _spec["paths"]!.AsObject().ToDictionary(p => p.Key, p => p.Value!["post"]!["operationId"]!.GetValue<string>());

    /// <summary>Whether the spec declares a <paramref name="status"/> response for <paramref name="path"/>.</summary>
    public bool Declares(string path, int status) =>
        _spec["paths"]![path]?["post"]?["responses"]?[status.ToString(CultureInfo.InvariantCulture)] is not null;

    /// <summary>Returns the validation errors of <paramref name="body"/> for that response, or an empty list.</summary>
    public IReadOnlyList<string> Validate(string path, int status, string body)
    {
        var response = _spec["paths"]![path]?["post"]?["responses"]?[status.ToString(CultureInfo.InvariantCulture)]
            ?? throw new InvalidOperationException($"The spec has no {status} response for {path}.");
        if (response["$ref"] is { } reference)
        {
            response = Resolve(reference.GetValue<string>());
        }

        var schemaNode = ConvertSchema(response["content"]!["application/json"]!["schema"]!.DeepClone())!.AsObject();
        schemaNode["$defs"] = _defs.DeepClone();
        var schema = JsonSchema.FromText(schemaNode.ToJsonString());
        using var document = System.Text.Json.JsonDocument.Parse(body);
        var result = schema.Evaluate(
            document.RootElement,
            new EvaluationOptions { OutputFormat = OutputFormat.List, RequireFormatValidation = true });
        if (result.IsValid)
        {
            return [];
        }

        var errors = (result.Details ?? [])
            .Prepend(result)
            .Where(d => d.Errors is { Count: > 0 })
            .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}"))
            .ToList();
        return errors.Count > 0 ? errors : ["invalid"];
    }

    private JsonNode Resolve(string reference)
    {
        JsonNode node = _spec;
        foreach (var part in reference.TrimStart('#', '/').Split('/'))
        {
            node = node[part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)]!;
        }

        return node;
    }

    private static JsonNode? ConvertSchema(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj["$ref"] is JsonValue reference)
                {
                    obj["$ref"] = reference.GetValue<string>().Replace("#/components/schemas/", "#/$defs/", StringComparison.Ordinal);
                }

                if (obj["nullable"] is JsonValue nullable && nullable.GetValue<bool>() && obj["type"] is JsonValue type)
                {
                    obj["type"] = new JsonArray(type.GetValue<string>(), "null");
                }

                obj.Remove("nullable");
                obj.Remove("example");
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    obj[key] = ConvertSchema(obj[key]?.DeepClone());
                }

                return obj;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    array[i] = ConvertSchema(array[i]?.DeepClone());
                }

                return array;
            default:
                return node;
        }
    }

    private static JsonNode? ToJson(YamlNode node) => node switch
    {
        YamlMappingNode map => new JsonObject(map.Children.Select(kv =>
            KeyValuePair.Create(((YamlScalarNode)kv.Key).Value!, ToJson(kv.Value)))),
        YamlSequenceNode seq => new JsonArray(seq.Children.Select(ToJson).ToArray()),
        YamlScalarNode scalar => Scalar(scalar),
        _ => throw new NotSupportedException(node.GetType().Name),
    };

    private static JsonValue? Scalar(YamlScalarNode scalar)
    {
        var value = scalar.Value ?? string.Empty;
        if (scalar.Style is not YamlDotNet.Core.ScalarStyle.Plain)
        {
            return JsonValue.Create(value);
        }

        return value switch
        {
            "null" or "~" or "" => null,
            "true" => JsonValue.Create(true),
            "false" => JsonValue.Create(false),
            _ when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) => JsonValue.Create(l),
            _ when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => JsonValue.Create(d),
            _ => JsonValue.Create(value),
        };
    }
}
