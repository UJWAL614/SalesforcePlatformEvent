using System.Net;
using System.Text.Json;
using CrmSync.Application.Abstractions;

namespace CrmSync.Infrastructure.Salesforce;

/// <summary>
/// Calls the Apex REST validation endpoints from design document section 9:
/// POST /services/apexrest/crmsync/v1/accounts/validate (and contacts). It returns one verdict per record,
/// including the possible-duplicate check. Apex REST paths have no API version.
/// </summary>
public sealed class SalesforceApexValidator : ISalesforceRecordValidator
{
    private readonly SalesforceRestClient _rest;

    public SalesforceApexValidator(SalesforceRestClient rest)
    {
        _rest = rest;
    }

    public async Task<IReadOnlyList<RecordCheck>> ValidateAsync(
        string salesforceObject,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> records,
        CancellationToken ct = default)
    {
        if (records.Count == 0) return Array.Empty<RecordCheck>();

        var segment = salesforceObject switch
        {
            "Account" => "accounts",
            "Contact" => "contacts",
            _ => throw new ArgumentException("Apex validation exists for Account and Contact only.")
        };

        var (status, text) = await _rest.SendAsync(
            HttpMethod.Post, $"/services/apexrest/crmsync/v1/{segment}/validate", JsonSerializer.Serialize(records), ct);

        if (status == HttpStatusCode.NotFound)
            throw new SalesforceCallException("APEX_NOT_DEPLOYED",
                $"The Apex endpoint /crmsync/v1/{segment}/validate was not found. Deploy the Apex classes, or set Sync:Push:UseApexValidation to false.");

        if (status != HttpStatusCode.OK)
            throw SalesforceRestClient.Failure(status, text);

        using var doc = JsonDocument.Parse(text);
        var checks = new List<RecordCheck>();

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var errors = item.TryGetProperty("errors", out var e) && e.ValueKind == JsonValueKind.Array
                ? e.EnumerateArray().Select(x => x.GetString() ?? "").ToList()
                : new List<string>();

            checks.Add(new RecordCheck(
                item.TryGetProperty("sourceId", out var id) ? id.GetString() ?? "" : "",
                item.TryGetProperty("valid", out var v) && v.ValueKind == JsonValueKind.True,
                errors));
        }

        return checks;
    }
}
