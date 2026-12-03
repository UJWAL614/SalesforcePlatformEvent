namespace CrmSync.Infrastructure.Salesforce;

public sealed class SalesforceOptions
{
    public const string SectionName = "Salesforce";

    public string ClientId { get; set; } = "";        // Connected App consumer key
    public string Username { get; set; } = "";        // integration user
    public string PrivateKeyPath { get; set; } = "";  // path to server.key (PEM)
    public string LoginUrl { get; set; } = "https://login.salesforce.com";
    public string ApiVersion { get; set; } = "";
    public int BatchSize { get; set; } = 200;
}