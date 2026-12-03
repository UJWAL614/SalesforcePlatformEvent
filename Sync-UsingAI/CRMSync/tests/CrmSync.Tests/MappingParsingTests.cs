using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;
using Xunit;

namespace CrmSync.Tests;

// Pure unit tests: no database, no Salesforce, no Ollama.
public class MappingParsingTests
{
    // The example from the design document, section 10
    private const string DesignExample = """
    {
      "sourceTable": "dbo.Customer",
      "targetObject": "Account",
      "externalIdField": "SourceId__c",
      "rules": [
        { "sourceColumn": "CustomerId", "targetField": "SourceId__c",
          "transform": { "type": "None" }, "confidence": 0.99,
          "reason": "Primary key used as the External ID" },
        { "sourceColumn": "CompanyName", "targetField": "Name",
          "transform": { "type": "Trim" }, "confidence": 0.97,
          "reason": "Company name maps to the required Account Name" },
        { "sourceColumn": "Status", "targetField": "Type",
          "transform": { "type": "PicklistMap", "map": { "A": "Customer", "P": "Prospect" } },
          "confidence": 0.62,
          "reason": "Single-letter codes look like account types; please confirm" }
      ],
      "unmappedColumns": ["InternalNotes"]
    }
    """;

    [Fact]
    public void Parses_the_design_document_example()
    {
        var draft = MappingJsonParser.Parse(DesignExample);

        Assert.Equal("dbo.Customer", draft.SourceTable);
        Assert.Equal("Account", draft.TargetObject);
        Assert.Equal("SourceId__c", draft.ExternalIdField);
        Assert.Equal(3, draft.Rules.Count);
        Assert.Equal(new[] { "InternalNotes" }, draft.UnmappedColumns);

        var status = draft.Rules[2];
        Assert.Equal("Status", status.SourceColumn);
        Assert.Equal("Type", status.TargetField);
        Assert.Equal(TransformType.PicklistMap, status.Transform.Type);
        Assert.Equal("Customer", status.Transform.Map!["A"]);
        Assert.Equal("Prospect", status.Transform.Map!["P"]);
        Assert.Equal(0.62m, status.Confidence);
    }

    [Fact]
    public void Accepts_code_fences_and_text_around_the_json()
    {
        var wrapped = "Here is the mapping:\n```json\n" + DesignExample + "\n```\nHope this helps.";
        Assert.Equal(3, MappingJsonParser.Parse(wrapped).Rules.Count);
    }

    [Fact]
    public void Property_names_and_transform_names_ignore_case()
    {
        var draft = MappingJsonParser.Parse("""
        { "SourceTable": "dbo.Customer", "TargetObject": "Account", "ExternalIdField": "SourceId__c",
          "Rules": [ { "SourceColumn": "CompanyName", "TargetField": "Name", "Transform": "trim", "Confidence": 0.9 } ] }
        """);

        Assert.Equal(TransformType.Trim, draft.Rules[0].Transform.Type);
        Assert.Empty(draft.UnmappedColumns);
    }

    [Fact]
    public void Reads_default_and_concat_settings_and_a_null_target()
    {
        var draft = MappingJsonParser.Parse("""
        { "sourceTable": "dbo.Customer", "targetObject": "Account", "externalIdField": "SourceId__c",
          "rules": [
            { "sourceColumn": "Industry", "targetField": "Industry", "transform": { "type": "Default", "value": "Technology" }, "confidence": 0.8 },
            { "sourceColumn": "FirstName", "targetField": "Name", "transform": { "type": "Concat", "separator": " " }, "confidence": 0.8 },
            { "sourceColumn": "InternalNotes", "targetField": null, "transform": { "type": "None" }, "confidence": 0.5 }
          ] }
        """);

        Assert.Equal("Technology", draft.Rules[0].Transform.Value);
        Assert.Equal(" ", draft.Rules[1].Transform.Separator);
        Assert.Null(draft.Rules[2].TargetField);
    }

    [Fact]
    public void Missing_transform_and_confidence_use_defaults()
    {
        var draft = MappingJsonParser.Parse("""
        { "sourceTable": "dbo.Customer", "targetObject": "Account", "externalIdField": "SourceId__c",
          "rules": [ { "sourceColumn": "City", "targetField": "BillingCity" } ] }
        """);

        Assert.Equal(TransformType.None, draft.Rules[0].Transform.Type);
        Assert.Equal(0m, draft.Rules[0].Confidence);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("I cannot help with that.")]
    [InlineData("{ not json }")]
    [InlineData("[1, 2, 3]")]
    public void Rejects_replies_that_are_not_a_json_object(string? text)
    {
        Assert.Throws<MappingParseException>(() => MappingJsonParser.Parse(text));
    }

    [Fact]
    public void Rejects_a_reply_without_rules()
    {
        var ex = Assert.Throws<MappingParseException>(() => MappingJsonParser.Parse("""
        { "sourceTable": "dbo.Customer", "targetObject": "Account", "externalIdField": "SourceId__c" }
        """));
        Assert.Contains("rules", ex.Message);
    }

    [Fact]
    public void Rejects_a_missing_external_id_field()
    {
        var ex = Assert.Throws<MappingParseException>(() => MappingJsonParser.Parse("""
        { "sourceTable": "dbo.Customer", "targetObject": "Account", "rules": [] }
        """));
        Assert.Contains("externalIdField", ex.Message);
    }

    [Fact]
    public void Rejects_a_transform_that_is_not_on_the_allowed_list()
    {
        var ex = Assert.Throws<MappingParseException>(() => MappingJsonParser.Parse("""
        { "sourceTable": "dbo.Customer", "targetObject": "Account", "externalIdField": "SourceId__c",
          "rules": [ { "sourceColumn": "City", "targetField": "BillingCity", "transform": { "type": "RunSql" } } ] }
        """));
        Assert.Contains("RunSql", ex.Message);
    }

    // ---------- SampleMasker ----------

    [Theory]
    [InlineData("Northwind Traders", "Aaaaaaaaa Aaaaaaa")]
    [InlineData("+1-555-0100", "+9-999-9999")]
    [InlineData("ray@example.com", "aaa@aaaaaaa.aaa")]
    [InlineData("A", "A")]     // short codes are kept: they help with picklist mapping
    [InlineData("P", "P")]
    [InlineData("USA", "USA")]
    public void Masker_keeps_the_shape_but_not_the_data(string input, string expected)
    {
        Assert.Equal(expected, SampleMasker.Mask(input));
    }

    [Fact]
    public void Masker_keeps_nulls_and_masks_whole_rows()
    {
        Assert.Null(SampleMasker.Mask(null));

        var row = SampleMasker.MaskRow(new Dictionary<string, string?>
        {
            ["CompanyName"] = "Northwind Traders",
            ["Status"] = "A",
            ["Phone"] = null
        });

        Assert.Equal("Aaaaaaaaa Aaaaaaa", row["CompanyName"]);
        Assert.Equal("A", row["Status"]);
        Assert.Null(row["Phone"]);
    }
}