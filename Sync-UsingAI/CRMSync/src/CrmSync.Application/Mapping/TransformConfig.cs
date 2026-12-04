using System.Text.Json;
using System.Text.Json.Serialization;
using CrmSync.Domain.Mapping;

namespace CrmSync.Application.Mapping;

/// <summary>
/// Converts the settings of a transform (map, value, separator) to and from the JSON stored in
/// sync.MappingRule.TransformConfig. The transform type has its own column.
/// </summary>
public static class TransformConfig
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal sealed class Config
    {
        public Dictionary<string, string>? Map { get; set; }
        public string? Value { get; set; }
        public string? Separator { get; set; }
    }

    /// <summary>Returns null when the transform has no settings (the column then stays NULL).</summary>
    public static string? ToJson(TransformSpec transform)
    {
        if (transform.Map is null && transform.Value is null && transform.Separator is null)
            return null;

        return JsonSerializer.Serialize(new Config
        {
            Map = transform.Map?.ToDictionary(kv => kv.Key, kv => kv.Value),
            Value = transform.Value,
            Separator = transform.Separator
        }, Options);
    }

    public static TransformSpec FromJson(TransformType type, string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new TransformSpec(type);

        var config = JsonSerializer.Deserialize<Config>(json, Options);
        return new TransformSpec(type, config?.Map, config?.Value, config?.Separator);
    }
}
