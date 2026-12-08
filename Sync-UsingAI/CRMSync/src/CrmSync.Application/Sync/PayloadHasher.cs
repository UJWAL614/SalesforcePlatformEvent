using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CrmSync.Application.Sync;

/// <summary>
/// SHA-256 of a payload (design document, "Push rules" step 3). The same values always give the same hash,
/// whatever order the fields were added in, so an unchanged row is recognised and skipped.
/// </summary>
public static class PayloadHasher
{
    public static byte[] Hash(IReadOnlyDictionary<string, object?> payload)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var kv in payload.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                writer.WritePropertyName(kv.Key.ToLowerInvariant());
                JsonSerializer.Serialize(writer, kv.Value);
            }
            writer.WriteEndObject();
        }

        return SHA256.HashData(stream.ToArray());
    }
}
