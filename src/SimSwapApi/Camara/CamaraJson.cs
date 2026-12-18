using System.Text.Json;
using System.Text.Json.Serialization;

namespace SimSwapApi.Camara;

internal static class CamaraJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict,
    };
}
