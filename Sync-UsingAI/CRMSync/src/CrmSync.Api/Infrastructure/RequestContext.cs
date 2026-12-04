namespace CrmSync.Api.Infrastructure;

/// <summary>Per-request values the endpoints pass on to the application layer.</summary>
public static class RequestContext
{
    public const string CorrelationHeader = "X-Correlation-Id";
    public const string CorrelationItemKey = "CrmSync.CorrelationId";

    public static Guid CorrelationId(HttpContext http) =>
        http.Items.TryGetValue(CorrelationItemKey, out var value) && value is Guid id ? id : Guid.NewGuid();

    /// <summary>
    /// Who is calling. There is no sign-in yet, so this is the X-User header or "api-user".
    /// It is stored as CreatedBy / ApprovedBy. Replace it with the signed-in user when authentication is added.
    /// </summary>
    public static string User(HttpContext http)
    {
        var header = http.Request.Headers["X-User"].FirstOrDefault();
        return string.IsNullOrWhiteSpace(header) ? "api-user" : header.Trim();
    }
}
