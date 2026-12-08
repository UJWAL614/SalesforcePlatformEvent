using System.Net;
using System.Text.Json;
using CrmSync.Application.Abstractions;

namespace CrmSync.Infrastructure.Salesforce;

/// <summary>
/// Upserts a batch with PATCH /services/data/vXX.X/composite/sobjects/{object}/{externalIdField}
/// and allOrNone=false, so one bad record does not stop the other 199.
/// </summary>
public sealed class SalesforceRecordWriter : ISalesforceWriter
{
    public const int MaxBatch = 200;

    private readonly SalesforceRestClient _rest;

    public SalesforceRecordWriter(SalesforceRestClient rest)
    {
        _rest = rest;
    }

    public async Task<IReadOnlyList<UpsertOutcome>> UpsertAsync(
        string salesforceObject,
        string externalIdField,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> records,
        CancellationToken ct = default)
    {
        if (records.Count == 0) return Array.Empty<UpsertOutcome>();
        if (records.Count > MaxBatch)
            throw new ArgumentException($"The Composite API takes at most {MaxBatch} records per call; got {records.Count}.");

        var body = new Dictionary<string, object?>
        {
            ["allOrNone"] = false,
            ["records"] = records.Select(r => ToSObject(salesforceObject, r)).ToList()
        };

        var version = await _rest.ApiVersionAsync(ct);
        var path = $"/services/data/v{version}/composite/sobjects/{Uri.EscapeDataString(salesforceObject)}/{Uri.EscapeDataString(externalIdField)}";

        var (status, text) = await _rest.SendAsync(HttpMethod.Patch, path, JsonSerializer.Serialize(body), ct);

        if (status != HttpStatusCode.OK)
            throw SalesforceRestClient.Failure(status, text);

        return Parse(text, records.Count);
    }

    // { "attributes": { "type": "Account" }, "SourceId__c": "1", "Name": "..." }
    private static Dictionary<string, object?> ToSObject(string type, IReadOnlyDictionary<string, object?> payload)
    {
        var record = new Dictionary<string, object?> { ["attributes"] = new { type } };
        foreach (var kv in payload)
            record[kv.Key] = kv.Value;
        return record;
    }

    private static IReadOnlyList<UpsertOutcome> Parse(string json, int expected)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() != expected)
            throw new SalesforceCallException("UNEXPECTED_RESPONSE",
                $"Salesforce answered an unexpected result for {expected} records.");

        var outcomes = new List<UpsertOutcome>(expected);

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var success = item.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;

            if (success)
            {
                var id = item.TryGetProperty("id", out var i) ? i.GetString() : null;
                var created = item.TryGetProperty("created", out var c) && c.ValueKind == JsonValueKind.True;
                outcomes.Add(new UpsertOutcome(true, id, created, null, null));
                continue;
            }

            string? code = null, message = null;
            if (item.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
            {
                var first = errors[0];
                code = first.TryGetProperty("statusCode", out var sc) ? sc.GetString() : null;
                message = first.TryGetProperty("message", out var m) ? m.GetString() : null;

                if (first.TryGetProperty("fields", out var f) && f.ValueKind == JsonValueKind.Array && f.GetArrayLength() > 0)
                    message += " (fields: " + string.Join(", ", f.EnumerateArray().Select(x => x.GetString())) + ")";
            }

            outcomes.Add(new UpsertOutcome(false, null, false, code ?? "UNKNOWN_ERROR", message));
        }

        return outcomes;
    }
}
