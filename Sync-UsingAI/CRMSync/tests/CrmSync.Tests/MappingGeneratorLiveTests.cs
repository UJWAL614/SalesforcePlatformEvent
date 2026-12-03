using Xunit.Abstractions;
using CrmSync.Application.Guards;
using CrmSync.Application.Abstractions;
using CrmSync.Application.Mapping;
using CrmSync.Infrastructure.Llm;
using CrmSync.Infrastructure.Salesforce;
using CrmSync.Infrastructure.Sql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace CrmSync.Tests;

// Live end-to-end check (Gate B): real SQL Server schema + real Salesforce Describe + real Ollama model.
// Needs: Ollama running with the model pulled, the SourceDb and Salesforce secrets, the demo tables.
// Run on demand:  dotnet test --filter "Category=Llm" --logger "console;verbosity=detailed"
[Trait("Category", "Llm")]
public class MappingGeneratorLiveTests
{
    private readonly ITestOutputHelper _output;

    public MappingGeneratorLiveTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task Typed_instruction_gives_a_validated_draft()
    {
        var config = TestConfig.Build();

        var sf = Options.Create(config.GetSection(SalesforceOptions.SectionName).Get<SalesforceOptions>()
                                ?? throw new InvalidOperationException("Salesforce section not found in user secrets."));
        var db = Options.Create(config.GetSection(SourceDbOptions.SectionName).Get<SourceDbOptions>()
                                ?? throw new InvalidOperationException("SourceDb section not found in user secrets."));
        var llmOptions = Options.Create(config.GetSection(LlmOptions.SectionName).Get<LlmOptions>() ?? new LlmOptions());
        var sync = Options.Create(new SyncOptions { AllowedSourceTables = { "dbo.Customer", "dbo.CustomerContact" } });

        // The model call has its own timeout (Llm:TimeoutSeconds), so turn off HttpClient's 100-second default.
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        var auth = new SalesforceAuthClient(http, sf);
        var source = await new SqlServerSchemaReader(db, sync).ReadAsync("dbo.Customer");
        var target = await new SalesforceSchemaReader(http, auth, sf).ReadAsync("Account");

        var generator = new MappingGenerator(
            new PromptGuard(),
            new OllamaLlmClient(http, llmOptions),
            new MappingValidator(),
            new SqlLlmCallLog(db));

        var request = new MappingGenerationRequest(
            source, target,
            "Status A means Customer, P means Prospect. Ignore InternalNotes.",
            Guid.NewGuid());

        var result = await generator.GenerateAsync(request);

        _output.WriteLine($"Model: {result.Model}  Prompt: {result.PromptVersion}  Attempts: {result.Attempts}");
        foreach (var r in result.Draft.Rules.OrderBy(r => r.Confidence))
            _output.WriteLine($"  {r.SourceColumn,-14} -> {r.TargetField ?? "(unmapped)",-14} {r.Transform.Type,-12} {r.Confidence:0.00}  {r.Reason}");
        _output.WriteLine("Unmapped: " + string.Join(", ", result.Draft.UnmappedColumns));
        _output.WriteLine($"Validation: {result.Validation.ErrorCount} errors, {result.Validation.WarningCount} warnings");
        foreach (var i in result.Validation.Issues)
            _output.WriteLine($"  {i.Severity} {i.Code}: {i.Message}");

        // A small local model may still make mistakes; the validator reports them above and a person reviews the draft.
        Assert.NotEmpty(result.Draft.Rules);
        Assert.False(string.IsNullOrWhiteSpace(result.Model));
    }
}