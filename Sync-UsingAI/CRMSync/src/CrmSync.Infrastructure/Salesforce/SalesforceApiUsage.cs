using System.Globalization;
using System.Net.Http;

namespace CrmSync.Infrastructure.Salesforce;

public sealed record ApiUsageSnapshot(int Used, int Limit, DateTime ReadAtUtc)
{
    public double Percent => Limit == 0 ? 0 : Math.Round(Used * 100.0 / Limit, 1);
}

/// <summary>
/// Remembers the last Sforce-Limit-Info header ("api-usage=25/15000") so the dashboard can show API usage
/// without spending an API call to ask for it.
/// </summary>
public sealed class SalesforceApiUsage
{
    private volatile ApiUsageSnapshot? _latest;

    public ApiUsageSnapshot? Latest => _latest;

    public void Update(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Sforce-Limit-Info", out var values)) return;

        foreach (var value in values)
        {
            const string key = "api-usage=";
            var start = value.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (start < 0) continue;

            var parts = value[(start + key.Length)..].Split('/');
            if (parts.Length == 2
                && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var used)
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var limit))
            {
                _latest = new ApiUsageSnapshot(used, limit, DateTime.UtcNow);
                return;
            }
        }
    }
}
