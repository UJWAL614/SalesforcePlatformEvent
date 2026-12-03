using Microsoft.Extensions.Configuration;

namespace CrmSync.Tests;

internal static class TestConfig
{
    // Use the same GUID that is in SalesforceAuthTests.cs (the one that holds your secrets).
    public const string UserSecretsId = "dotnet-CrmSync.Worker-079c2470-1da9-414d-b166-0be216c0697f";

    public static IConfigurationRoot Build() =>
        new ConfigurationBuilder().AddUserSecrets(UserSecretsId).Build();
}
