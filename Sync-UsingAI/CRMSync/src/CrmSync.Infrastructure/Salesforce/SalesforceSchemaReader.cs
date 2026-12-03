using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CrmSync.Application.Abstractions;
using CrmSync.Domain.Schema;
using Microsoft.Extensions.Options;

namespace CrmSync.Infrastructure.Salesforce;

public sealed class SalesforceApiException : Exception
{
    public HttpStatusCode StatusCode { get; }

    public SalesforceApiException(HttpStatusCode statusCode, string message) : base(message)
    {
        StatusCode = statusCode;
    }
}

/// <summary>
/// Reads an object's fields from GET /services/data/vXX.X/sobjects/{object}/describe
/// and maps them into the common SchemaObject model.
/// </summary>
public sealed class SalesforceSchemaReader : ISalesforceSchemaReader
{
    private const string ExternalIdName = "SourceId__c";

    private readonly HttpClient _http;
    private readonly ISalesforceAuthClient _auth;
    private readonly SalesforceOptions _opt;
    private string? _apiVersion;

    public SalesforceSchemaReader(HttpClient http, ISalesforceAuthClient auth, IOptions<SalesforceOptions> options)
    {
        _http = http;
        _auth = auth;
        _opt = options.Value;
    }

    public async Task<SchemaObject> ReadAsync(string objectName, CancellationToken ct = default)
    {
        var version = await GetApiVersionAsync(ct);
        var path = $"/services/data/v{version}/sobjects/{Uri.EscapeDataString(objectName)}/describe";
        var json = await GetJsonAsync(path, ct);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var fields = new List<SchemaField>();
        foreach (var f in root.GetProperty("fields").EnumerateArray())
        {
            var createable = Bool(f, "createable");
            var nillable = Bool(f, "nillable");
            var defaulted = Bool(f, "defaultedOnCreate");

            int? length = f.TryGetProperty("length", out var l) && l.ValueKind == JsonValueKind.Number && l.GetInt32() > 0
                ? l.GetInt32()
                : null;

            var picklist = new List<string>();
            if (f.TryGetProperty("picklistValues", out var pv) && pv.ValueKind == JsonValueKind.Array)
            {
                foreach (var v in pv.EnumerateArray())
                {
                    if (Bool(v, "active") && v.TryGetProperty("value", out var val) && val.GetString() is { } s)
                        picklist.Add(s);
                }
            }

            fields.Add(new SchemaField(
                Name: f.GetProperty("name").GetString()!,
                Label: f.TryGetProperty("label", out var lab) ? lab.GetString() ?? "" : "",
                DataType: f.GetProperty("type").GetString()!,
                Length: length,
                Nullable: nillable,
                // Required on insert: createable, not nullable, and no default value
                Required: createable && !nillable && !defaulted,
                Createable: createable,
                Updateable: Bool(f, "updateable"),
                PicklistValues: picklist,
                IsExternalId: Bool(f, "externalId")));
        }

        var key = fields.FirstOrDefault(x => x.IsExternalId && x.Name == ExternalIdName)
                  ?? fields.FirstOrDefault(x => x.IsExternalId);

        return new SchemaObject(root.GetProperty("name").GetString()!, fields, key?.Name);
    }

    // Use the configured API version, or ask the org for its newest one.
    private async Task<string> GetApiVersionAsync(CancellationToken ct)
    {
        if (_apiVersion is not null) return _apiVersion;

        if (!string.IsNullOrWhiteSpace(_opt.ApiVersion))
        {
            _apiVersion = _opt.ApiVersion.Trim().TrimStart('v', 'V');
            return _apiVersion;
        }

        var json = await GetJsonAsync("/services/data", ct);
        using var doc = JsonDocument.Parse(json);
        _apiVersion = doc.RootElement.EnumerateArray()
            .Select(e => e.GetProperty("version").GetString()!)
            .OrderByDescending(v => double.Parse(v, CultureInfo.InvariantCulture))
            .First();
        return _apiVersion;
    }

    // GET with a bearer token; on 401 the token is dropped and the call is retried once.
    private async Task<string> GetJsonAsync(string path, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = await _auth.GetTokenAsync(ct);
            using var request = new HttpRequestMessage(HttpMethod.Get, token.InstanceUrl.TrimEnd('/') + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

            using var response = await _http.SendAsync(request, ct);

            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                _auth.Invalidate();
                continue;
            }

            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                var shortBody = body.Length > 300 ? body[..300] : body;
                throw new SalesforceApiException(response.StatusCode,
                    $"Salesforce GET {path} failed ({(int)response.StatusCode}): {shortBody}");
            }

            return body;
        }
    }

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;
}