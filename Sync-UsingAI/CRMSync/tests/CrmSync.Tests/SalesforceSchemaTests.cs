using CrmSync.Infrastructure.Salesforce;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace CrmSync.Tests;

// Runs only on demand:  dotnet test --filter "Category=Salesforce"
[Trait("Category", "Salesforce")]
public class SalesforceSchemaTests
{
    private const string UserSecretsId = "dotnet-CrmSync.Worker-079c2470-1da9-414d-b166-0be216c0697f";

    [Theory]
    [InlineData("Account", "Name")]
    [InlineData("Contact", "LastName")]
    public async Task Describe_returns_standard_and_custom_fields(string objectName, string requiredStandardField)
    {
        var config = new ConfigurationBuilder().AddUserSecrets(UserSecretsId).Build();
        var options = Options.Create(
            config.GetSection(SalesforceOptions.SectionName).Get<SalesforceOptions>()
            ?? throw new InvalidOperationException("Salesforce section not found in user secrets."));

        using var http = new HttpClient();
        var auth = new SalesforceAuthClient(http, options);
        var reader = new SalesforceSchemaReader(http, auth, options);

        var schema = await reader.ReadAsync(objectName);

        Assert.Equal(objectName, schema.Name);
        Assert.NotEmpty(schema.Fields);

        // The standard required field is detected as Required
        Assert.True(schema.Fields.Single(f => f.Name == requiredStandardField).Required);

        // If this fails, the custom field is missing or not visible to the integration user
        // (check the field exists and the CrmSync_Integration permission set grants access).
        var sourceId = schema.Fields.SingleOrDefault(f => f.Name == "SourceId__c");
        Assert.NotNull(sourceId);
        Assert.True(sourceId!.IsExternalId);
        Assert.Equal("SourceId__c", schema.KeyField);
    }
}
