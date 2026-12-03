using System.Globalization;
using System.Text.Json;
using CrmSync.Domain.Mapping;

namespace CrmSync.Application.Mapping;

/// <summary>The model output is not JSON, or does not match the mapping shape. The message is sent back to the model on the retry.</summary>
public sealed class MappingParseException : Exception
{
    public MappingParseException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Turns the model's reply into a MappingDraft. Strict about shape, forgiving about case and stray code fences.</summary>
public static class MappingJsonParser
{
    public static MappingDraft Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new MappingParseException("The reply was empty.");

        var json = ExtractJsonObject(text);

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            throw new MappingParseException("The reply is not valid JSON: " + ex.Message, ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new MappingParseException("The reply must be one JSON object.");

            var sourceTable = RequiredString(root, "sourceTable");
            var targetObject = RequiredString(root, "targetObject");
            var externalId = RequiredString(root, "externalIdField");

            if (!TryGet(root, "rules", out var rulesEl) || rulesEl.ValueKind != JsonValueKind.Array)
                throw new MappingParseException("'rules' must be an array.");

            var rules = new List<MappingRuleDraft>();
            var index = 0;
            foreach (var r in rulesEl.EnumerateArray())
                rules.Add(ParseRule(r, index++));

            var unmapped = new List<string>();
            if (TryGet(root, "unmappedColumns", out var un) && un.ValueKind != JsonValueKind.Null)
            {
                if (un.ValueKind != JsonValueKind.Array)
                    throw new MappingParseException("'unmappedColumns' must be an array of column names.");
                foreach (var item in un.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                        throw new MappingParseException("'unmappedColumns' must contain only strings.");
                    unmapped.Add(item.GetString()!);
                }
            }

            return new MappingDraft(sourceTable, targetObject, externalId, rules, unmapped);
        }
    }

    private static MappingRuleDraft ParseRule(JsonElement r, int index)
    {
        if (r.ValueKind != JsonValueKind.Object)
            throw new MappingParseException($"rules[{index}] must be an object.");

        var column = RequiredString(r, "sourceColumn", $"rules[{index}]");

        string? target = null;
        if (TryGet(r, "targetField", out var t) && t.ValueKind != JsonValueKind.Null)
        {
            if (t.ValueKind != JsonValueKind.String)
                throw new MappingParseException($"rules[{index}].targetField must be a string or null.");
            target = string.IsNullOrWhiteSpace(t.GetString()) ? null : t.GetString();
        }

        var transform = TryGet(r, "transform", out var tr) && tr.ValueKind != JsonValueKind.Null
            ? ParseTransform(tr, index)
            : new TransformSpec();

        decimal confidence = 0m;
        if (TryGet(r, "confidence", out var c))
        {
            if (c.ValueKind == JsonValueKind.Number)
                confidence = c.GetDecimal();
            else if (c.ValueKind == JsonValueKind.String &&
                     decimal.TryParse(c.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                confidence = parsed;
            else
                throw new MappingParseException($"rules[{index}].confidence must be a number from 0 to 1.");
        }

        string? reason = TryGet(r, "reason", out var rs) && rs.ValueKind == JsonValueKind.String ? rs.GetString() : null;

        return new MappingRuleDraft(column, target, transform, confidence, reason);
    }

    private static TransformSpec ParseTransform(JsonElement t, int index)
    {
        // Be forgiving if the model writes "transform": "Trim"
        if (t.ValueKind == JsonValueKind.String)
            return new TransformSpec(ParseType(t.GetString(), index));

        if (t.ValueKind != JsonValueKind.Object)
            throw new MappingParseException($"rules[{index}].transform must be an object.");

        var type = TryGet(t, "type", out var ty) && ty.ValueKind == JsonValueKind.String
            ? ParseType(ty.GetString(), index)
            : TransformType.None;

        Dictionary<string, string>? map = null;
        if (TryGet(t, "map", out var m) && m.ValueKind == JsonValueKind.Object)
        {
            map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in m.EnumerateObject())
                map[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.ToString();
        }

        string? value = TryGet(t, "value", out var v) && v.ValueKind != JsonValueKind.Null
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString())
            : null;

        string? separator = TryGet(t, "separator", out var sp) && sp.ValueKind == JsonValueKind.String ? sp.GetString() : null;

        return new TransformSpec(type, map, value, separator);
    }

    private static TransformType ParseType(string? name, int index)
    {
        if (!string.IsNullOrWhiteSpace(name) &&
            Enum.TryParse<TransformType>(name.Trim(), ignoreCase: true, out var type) &&
            Enum.IsDefined(type))
            return type;

        throw new MappingParseException(
            $"rules[{index}].transform.type '{name}' is not allowed. Use None, Trim, DateFormat, PicklistMap, Concat, Default or Truncate.");
    }

    private static string RequiredString(JsonElement e, string name, string? where = null)
    {
        if (TryGet(e, name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()))
            return v.GetString()!.Trim();

        throw new MappingParseException($"'{(where is null ? name : where + "." + name)}' is required and must be a non-empty string.");
    }

    // Property names are matched ignoring case.
    private static bool TryGet(JsonElement e, string name, out JsonElement value)
    {
        foreach (var p in e.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = p.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    // Models sometimes wrap the object in ```json fences or add a sentence around it.
    private static string ExtractJsonObject(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            throw new MappingParseException("The reply does not contain a JSON object.");
        return text.Substring(start, end - start + 1);
    }
}