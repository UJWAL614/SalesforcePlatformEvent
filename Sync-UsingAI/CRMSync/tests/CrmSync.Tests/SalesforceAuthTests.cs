
using CrmSync.Infrastructure.Salesforce;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace CrmSync.Tests;

[Trait("Category", "Salesforce")]
public class SalesforceAuthTests
{
    private static SalesforceOptions LoadSalesforceOptions()
    {
        var config = new ConfigurationBuilder()
            .AddUserSecrets<SalesforceAuthTests>()
            .Build();

        return config
            .GetSection(SalesforceOptions.SectionName)
            .Get<SalesforceOptions>()
            ?? throw new InvalidOperationException(
                "Salesforce section not found in test project user secrets.");
    }

    [Fact]
    public async Task Jwt_login_returns_access_token_and_instance_url()
    {
        var options = LoadSalesforceOptions();

        using var http = new HttpClient();
        var client = new SalesforceAuthClient(
            http,
            Options.Create(options));

        var token = await client.GetTokenAsync();

        Assert.False(string.IsNullOrWhiteSpace(token.AccessToken));
        Assert.StartsWith("https://", token.InstanceUrl);
    }

    [Fact]
    public async Task Second_call_uses_cached_token()
    {
        var options = LoadSalesforceOptions();

        using var http = new HttpClient();
        var client = new SalesforceAuthClient(
            http,
            Options.Create(options));

        var first = await client.GetTokenAsync();
        var second = await client.GetTokenAsync();

        Assert.Equal(first.AccessToken, second.AccessToken);
    }
}
