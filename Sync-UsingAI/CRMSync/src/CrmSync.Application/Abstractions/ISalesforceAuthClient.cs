namespace CrmSync.Application.Abstractions;
public sealed record SalesforceToken(string AccessToken, string InstanceUrl);
public interface ISalesforceAuthClient
{
    /// <summary>Returns a cached access token, or logs in with the JWT bearer flow.</summary>
    Task<SalesforceToken> GetTokenAsync(CancellationToken ct = default);

    /// <summary>Call after a 401 INVALID_SESSION_ID so the next call logs in again.</summary>
    void Invalidate();
}