using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CrmSync.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace CrmSync.Infrastructure.Salesforce;

/// <summary>
/// One place for authenticated Salesforce REST calls: bearer token, one re-login on 401, a short retry with
/// exponential backoff and jitter for 429 / 503 / network errors, and the API usage header.
/// (The design document names Polly for this; the same behaviour is kept here without another package.)
/// </summary>
public sealed class SalesforceRestClient
{
    private const int MaxAttempts = 4;

    private readonly HttpClient _http;
    private readonly ISalesforceAuthClient _auth;
    private readonly SalesforceOptions _opt;
    private readonly SalesforceApiUsage _usage;
    private string? _apiVersion;

    public SalesforceRestClient(
        HttpClient http, ISalesforceAuthClient auth, IOptions<SalesforceOptions> options, SalesforceApiUsage usage)
    {
        _http = http;
        _auth = auth;
        _opt = options.Value;
        _usage = usage;
    }

    /// <summary>The configured API version, or the newest one the org offers. Without the leading "v".</summary>
    public async Task<string> ApiVersionAsync(CancellationToken ct = default)
    {
        if (_apiVersion is not null) return _apiVersion;

        if (!string.IsNullOrWhiteSpace(_opt.ApiVersion))
        {
            _apiVersion = _opt.ApiVersion.Trim().TrimStart('v', 'V');
            return _apiVersion;
        }

        var (status, body) = await SendAsync(HttpMethod.Get, "/services/data", null, ct);
        if (status != HttpStatusCode.OK)
            throw Failure(status, body);

        using var doc = JsonDocument.Parse(body);
        _apiVersion = doc.RootElement.EnumerateArray()
            .Select(e => e.GetProperty("version").GetString()!)
            .OrderByDescending(v => double.Parse(v, CultureInfo.InvariantCulture))
            .First();
        return _apiVersion;
    }

    /// <summary>Sends a request. The path starts with "/services/...". Returns the status and body whatever the status is.</summary>
    public async Task<(HttpStatusCode Status, string Body)> SendAsync(
        HttpMethod method, string path, string? json, CancellationToken ct = default)
    {
        var refreshed = false;

        for (var attempt = 0; ; attempt++)
        {
            SalesforceToken token;
            try
            {
                token = await _auth.GetTokenAsync(ct);
            }
            catch (SalesforceAuthException ex)
            {
                throw new SalesforceCallException("AUTH_FAILED", "Salesforce login failed: " + ex.Message, ex);
            }

            using var request = new HttpRequestMessage(method, token.InstanceUrl.TrimEnd('/') + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            if (json is not null)
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, ct);
            }
            catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
            {
                if (attempt < MaxAttempts - 1)
                {
                    await Task.Delay(Backoff(attempt, null), ct);
                    continue;
                }
                throw new SalesforceCallException("UNAVAILABLE", "Salesforce could not be reached: " + ex.Message, ex);
            }

            using (response)
            {
                _usage.Update(response);

                if (response.StatusCode == HttpStatusCode.Unauthorized && !refreshed)
                {
                    refreshed = true;
                    _auth.Invalidate();
                    attempt--; // the re-login does not count as a retry
                    continue;
                }

                if ((response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                    && attempt < MaxAttempts - 1)
                {
                    await Task.Delay(Backoff(attempt, response.Headers.RetryAfter?.Delta), ct);
                    continue;
                }

                return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
            }
        }
    }

    /// <summary>Turns a failed response into an exception with a stable code taken from Salesforce's error body.</summary>
    public static SalesforceCallException Failure(HttpStatusCode status, string body)
    {
        string? code = null;
        string? message = null;

        try
        {
            using var doc = JsonDocument.Parse(body);
            var first = doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0
                ? doc.RootElement[0]
                : doc.RootElement;

            if (first.ValueKind == JsonValueKind.Object)
            {
                code = first.TryGetProperty("errorCode", out var c) ? c.GetString() : null;
                message = first.TryGetProperty("message", out var m) ? m.GetString() : null;
            }
        }
        catch (JsonException)
        {
            // not JSON; fall through to the generic text
        }

        code ??= status switch
        {
            HttpStatusCode.Unauthorized => "AUTH_FAILED",
            HttpStatusCode.TooManyRequests => "REQUEST_LIMIT_EXCEEDED",
            HttpStatusCode.ServiceUnavailable => "UNAVAILABLE",
            _ => $"SF_HTTP_{(int)status}"
        };

        var text = message ?? (body.Length > 300 ? body[..300] : body);
        return new SalesforceCallException(code, $"Salesforce returned {(int)status}: {text}");
    }

    private static TimeSpan Backoff(int attempt, TimeSpan? retryAfter)
    {
        if (retryAfter is { } wait && wait > TimeSpan.Zero)
            return wait > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : wait;

        var seconds = Math.Pow(2, attempt);                                  // 1, 2, 4
        var jitter = Random.Shared.NextDouble() * 0.5;                       // up to half a second
        return TimeSpan.FromSeconds(seconds + jitter);
    }
}
