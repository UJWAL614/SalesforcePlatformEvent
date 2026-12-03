using System.IdentityModel.Tokens.Jwt;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using CrmSync.Application.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CrmSync.Infrastructure.Salesforce;

public sealed class SalesforceAuthException : Exception
{
    public SalesforceAuthException(string message) : base(message) { }
}

/// <summary>
/// OAuth 2.0 JWT bearer flow: sign a short-lived JWT (RS256) with the private key,
/// POST it to /services/oauth2/token, cache the access token in memory.
/// </summary>
public sealed class SalesforceAuthClient : ISalesforceAuthClient
{
    // The JWT flow does not return expires_in, so refresh conservatively.
    private static readonly TimeSpan MaxTokenAge = TimeSpan.FromMinutes(30);

    private readonly HttpClient _http;
    private readonly SalesforceOptions _opt;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private SalesforceToken? _cached;
    private DateTimeOffset _cachedAt;

    public SalesforceAuthClient(HttpClient http, IOptions<SalesforceOptions> options)
    {
        _http = http;
        _opt = options.Value;
    }

    public async Task<SalesforceToken> GetTokenAsync(CancellationToken ct = default)
    {
        if (IsFresh()) return _cached!;

        await _lock.WaitAsync(ct);
        try
        {
            if (IsFresh()) return _cached!;

            var assertion = BuildAssertion();
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = assertion
            });

            var url = $"{LoginUrl}/services/oauth2/token";
            using var response = await _http.PostAsync(url, content, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
                throw new SalesforceAuthException(DescribeError(response, body));

            using var doc = JsonDocument.Parse(body);
            var accessToken = doc.RootElement.GetProperty("access_token").GetString();
            var instanceUrl = doc.RootElement.GetProperty("instance_url").GetString();

            if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(instanceUrl))
                throw new SalesforceAuthException("Token response did not contain access_token or instance_url.");

            _cached = new SalesforceToken(accessToken, instanceUrl);
            _cachedAt = DateTimeOffset.UtcNow;
            return _cached;
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Invalidate() => _cached = null;

    private bool IsFresh() =>
        _cached is not null && DateTimeOffset.UtcNow - _cachedAt < MaxTokenAge;

    private string LoginUrl => _opt.LoginUrl.TrimEnd('/');

    private string BuildAssertion()
    {
        if (string.IsNullOrWhiteSpace(_opt.ClientId) ||
            string.IsNullOrWhiteSpace(_opt.Username) ||
            string.IsNullOrWhiteSpace(_opt.PrivateKeyPath))
            throw new SalesforceAuthException(
                "Salesforce:ClientId, Salesforce:Username and Salesforce:PrivateKeyPath must be set (user secrets).");

        if (!File.Exists(_opt.PrivateKeyPath))
            throw new SalesforceAuthException($"Private key file not found: {_opt.PrivateKeyPath}");

        using var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(_opt.PrivateKeyPath));

        var credentials = new SigningCredentials(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSha256)
        {
            // The RSA object is disposed at the end of this method, so do not cache the provider.
            CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false }
        };

        var jwt = new JwtSecurityToken(
            issuer: _opt.ClientId,                                   // iss = consumer key
            audience: LoginUrl,                                      // aud = login URL
            claims: new[] { new Claim("sub", _opt.Username) },       // sub = integration username
            expires: DateTime.UtcNow.AddMinutes(3),                  // exp = now + 3 minutes
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    // Never include the assertion or tokens in error text.
    private static string DescribeError(HttpResponseMessage response, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var error = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : null;
            var desc = doc.RootElement.TryGetProperty("error_description", out var d) ? d.GetString() : null;
            return $"Salesforce login failed ({(int)response.StatusCode}): {error} - {desc}";
        }
        catch (JsonException)
        {
            return $"Salesforce login failed ({(int)response.StatusCode}).";
        }
    }
}