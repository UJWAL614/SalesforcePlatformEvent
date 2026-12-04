using CrmSync.Application.Abstractions;
using CrmSync.Application.Guards;
using CrmSync.Application.Mapping;
using CrmSync.Infrastructure.Llm;
using CrmSync.Infrastructure.Salesforce;
using CrmSync.Infrastructure.Sql;
using Microsoft.Extensions.Options;

namespace CrmSync.Api.Infrastructure;

public static class ServiceRegistration
{
    /// <summary>Settings, HTTP clients and every service the mapping use cases need.</summary>
    public static IServiceCollection AddCrmSync(this IServiceCollection services, IConfiguration config)
    {
        // ---- settings (secrets come from user-secrets in development; a missing one stops the app at start) ----
        services.AddOptions<SalesforceOptions>()
            .Bind(config.GetSection(SalesforceOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.ClientId)
                           && !string.IsNullOrWhiteSpace(o.Username)
                           && !string.IsNullOrWhiteSpace(o.PrivateKeyPath),
                "Salesforce:ClientId, Salesforce:Username and Salesforce:PrivateKeyPath are required.")
            .ValidateOnStart();

        services.AddOptions<SourceDbOptions>()
            .Bind(config.GetSection(SourceDbOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.ConnectionString),
                "SourceDb:ConnectionString is required.")
            .ValidateOnStart();

        services.AddOptions<SyncOptions>()
            .Bind(config.GetSection(SyncOptions.SectionName))
            .Validate(o => o.AllowedSourceTables.Count > 0,
                "Sync:AllowedSourceTables must list at least one table.")
            .ValidateOnStart();

        services.AddOptions<LlmOptions>().Bind(config.GetSection(LlmOptions.SectionName));

        // ---- HTTP clients ----
        services.AddHttpClient("salesforce", c => c.Timeout = TimeSpan.FromSeconds(60));
        // The model call has its own timeout (Llm:TimeoutSeconds); a local model on a CPU can take minutes.
        services.AddHttpClient("ollama", c => c.Timeout = Timeout.InfiniteTimeSpan);

        // ---- services (all are stateless apart from the cached Salesforce token, so one instance is shared) ----
        services.AddSingleton<ISalesforceAuthClient>(sp => new SalesforceAuthClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("salesforce"),
            sp.GetRequiredService<IOptions<SalesforceOptions>>()));

        services.AddSingleton<ISalesforceSchemaReader>(sp => new SalesforceSchemaReader(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("salesforce"),
            sp.GetRequiredService<ISalesforceAuthClient>(),
            sp.GetRequiredService<IOptions<SalesforceOptions>>()));

        services.AddSingleton<ISourceSchemaReader, SqlServerSchemaReader>();

        services.AddSingleton<ILlmClient>(sp => new OllamaLlmClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("ollama"),
            sp.GetRequiredService<IOptions<LlmOptions>>()));

        services.AddSingleton<IPromptGuard, PromptGuard>();
        services.AddSingleton<IMappingValidator, MappingValidator>();
        services.AddSingleton<ILlmCallLog, SqlLlmCallLog>();
        services.AddSingleton<IMappingGenerator, MappingGenerator>();
        services.AddSingleton<IMappingStore, SqlMappingStore>();
        services.AddSingleton<IMappingService, MappingService>();

        return services;
    }
}
