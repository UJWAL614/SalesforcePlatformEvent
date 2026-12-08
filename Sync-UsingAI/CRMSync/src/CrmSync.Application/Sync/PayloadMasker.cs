using CrmSync.Application.Mapping;
using CrmSync.Domain.Schema;

namespace CrmSync.Application.Sync;

/// <summary>
/// The preview shows payloads "exactly as they would be sent, with sensitive columns masked" (design document, section 4).
/// Email and phone values are reduced to their shape; the real payload that is sent is never masked.
/// </summary>
public static class PayloadMasker
{
    public static IReadOnlyDictionary<string, object?> Mask(IReadOnlyDictionary<string, object?> payload, SchemaObject target)
    {
        var sensitive = target.Fields
            .Where(f => f.DataType is "email" or "phone")
            .Select(f => f.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (sensitive.Count == 0) return payload;

        return payload.ToDictionary(
            kv => kv.Key,
            kv => sensitive.Contains(kv.Key) && kv.Value is string s ? SampleMasker.Mask(s) : kv.Value,
            StringComparer.OrdinalIgnoreCase);
    }
}
