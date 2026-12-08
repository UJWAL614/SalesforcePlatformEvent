using CrmSync.Application.Mapping;
using CrmSync.Application.Sync;
using CrmSync.Domain.Mapping;
using CrmSync.Domain.Schema;
using Xunit;

namespace CrmSync.Tests;

public class PayloadBuilderTests
{
    private static SchemaField F(
        string name, string type, int? length = null, bool required = false,
        string[]? picks = null, bool restricted = false, bool externalId = false) =>
        new(name, name, type, length, !required, required, true, true,
            picks ?? Array.Empty<string>(), externalId, false, restricted);

    private static readonly SchemaObject Account = new("Account", new[]
    {
        F("Name", "string", 255, required: true),
        F("Type", "picklist", picks: new[] { "Customer", "Prospect" }),
        F("Phone", "phone", 40),
        F("BillingCity", "string", 10),
        F("SourceId__c", "string", 80, externalId: true),
        F("Active__c", "boolean"),
        F("Opened__c", "date"),
        F("Stamp__c", "datetime"),
        F("Employees", "int")
    }, "SourceId__c");

    private static MappingDraft Map(params MappingRuleDraft[] rules) =>
        new("dbo.Customer", "Account", "SourceId__c", rules, Array.Empty<string>());

    private static MappingRuleDraft R(string column, string? target, TransformSpec? transform = null) =>
        new(column, target, transform ?? new TransformSpec(), 0.95m, null);

    private static SourceRow Row(params (string Column, object? Value)[] values)
    {
        var dict = values.ToDictionary(v => v.Column, v => v.Value, StringComparer.OrdinalIgnoreCase);
        var key = dict.TryGetValue("CustomerId", out var id) ? Convert.ToString(id) ?? "" : "";
        return new SourceRow(key, dict, null);
    }

    private static readonly TransformSpec Trim = new(TransformType.Trim);

    private static readonly TransformSpec StatusMap = new(TransformType.PicklistMap,
        Map: new Dictionary<string, string> { ["A"] = "Customer", ["P"] = "Prospect" });

    [Fact]
    public void Typical_row_is_trimmed_mapped_and_gets_a_text_key()
    {
        var mapping = Map(
            R("CustomerId", "SourceId__c"),
            R("CompanyName", "Name", Trim),
            R("Status", "Type", StatusMap));

        var result = PayloadBuilder.Build(mapping, Account,
            Row(("CustomerId", 1), ("CompanyName", " Northwind Traders "), ("Status", "A")));

        Assert.False(result.HasErrors);
        Assert.Empty(result.Issues);
        Assert.Equal("1", result.Payload["SourceId__c"]);      // an int key becomes text for the External ID
        Assert.Equal("Northwind Traders", result.Payload["Name"]);
        Assert.Equal("Customer", result.Payload["Type"]);
        Assert.Equal("1", result.SourceKey);
    }

    [Fact]
    public void Unmapped_picklist_code_fails_the_row()
    {
        var mapping = Map(R("CustomerId", "SourceId__c"), R("CompanyName", "Name"), R("Status", "Type", StatusMap));

        var result = PayloadBuilder.Build(mapping, Account,
            Row(("CustomerId", 2), ("CompanyName", "Fabrikam"), ("Status", "X")));

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "PICKLIST_CODE_UNMAPPED" && i.SourceColumn == "Status");
    }

    [Fact]
    public void Null_status_is_not_an_error()
    {
        var mapping = Map(R("CustomerId", "SourceId__c"), R("CompanyName", "Name"), R("Status", "Type", StatusMap));

        var result = PayloadBuilder.Build(mapping, Account,
            Row(("CustomerId", 3), ("CompanyName", "Contoso"), ("Status", null)));

        Assert.False(result.HasErrors);
        Assert.Null(result.Payload["Type"]);
    }

    [Fact]
    public void Concat_joins_columns_and_skips_nulls()
    {
        var concat = new TransformSpec(TransformType.Concat, Separator: " ");
        var mapping = Map(R("CustomerId", "SourceId__c"), R("FirstName", "Name", concat), R("LastName", "Name", concat));

        var both = PayloadBuilder.Build(mapping, Account, Row(("CustomerId", 1), ("FirstName", "Ann"), ("LastName", "Smith")));
        var one = PayloadBuilder.Build(mapping, Account, Row(("CustomerId", 2), ("FirstName", null), ("LastName", "Smith")));

        Assert.Equal("Ann Smith", both.Payload["Name"]);
        Assert.Equal("Smith", one.Payload["Name"]);
    }

    [Fact]
    public void Default_fills_a_missing_value()
    {
        var mapping = Map(R("CustomerId", "SourceId__c"), R("CompanyName", "Name"),
            R("Phone", "Phone", new TransformSpec(TransformType.Default, Value: "none")));

        var result = PayloadBuilder.Build(mapping, Account,
            Row(("CustomerId", 1), ("CompanyName", "Contoso"), ("Phone", null)));

        Assert.Equal("none", result.Payload["Phone"]);
    }

    [Fact]
    public void Truncate_cuts_the_text_and_warns()
    {
        var mapping = Map(R("CustomerId", "SourceId__c"), R("CompanyName", "Name"),
            R("City", "BillingCity", new TransformSpec(TransformType.Truncate)));

        var result = PayloadBuilder.Build(mapping, Account,
            Row(("CustomerId", 1), ("CompanyName", "Contoso"), ("City", "Johannesburg")));

        Assert.False(result.HasErrors);
        Assert.Equal("Johannesbu", result.Payload["BillingCity"]);
        Assert.Contains(result.Issues, i => i.Code == "TRUNCATED" && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void Text_that_is_too_long_without_truncate_fails_the_row()
    {
        var mapping = Map(R("CustomerId", "SourceId__c"), R("CompanyName", "Name"), R("City", "BillingCity"));

        var result = PayloadBuilder.Build(mapping, Account,
            Row(("CustomerId", 1), ("CompanyName", "Contoso"), ("City", "Johannesburg")));

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "STRING_TOO_LONG");
    }

    [Fact]
    public void Dates_go_out_as_iso_text_for_the_target_type()
    {
        var date = new DateTime(2024, 3, 5, 14, 30, 0, DateTimeKind.Unspecified);
        var mapping = Map(R("CustomerId", "SourceId__c"), R("CompanyName", "Name"),
            R("Opened", "Opened__c", new TransformSpec(TransformType.DateFormat)),
            R("Opened", "Stamp__c", new TransformSpec(TransformType.DateFormat)));

        var result = PayloadBuilder.Build(mapping, Account,
            Row(("CustomerId", 1), ("CompanyName", "Contoso"), ("Opened", date)));

        Assert.Equal("2024-03-05", result.Payload["Opened__c"]);
        Assert.Equal("2024-03-05T14:30:00.000Z", result.Payload["Stamp__c"]);
    }

    [Fact]
    public void A_date_salesforce_cannot_store_fails_the_row()
    {
        var mapping = Map(R("CustomerId", "SourceId__c"), R("CompanyName", "Name"),
            R("Opened", "Opened__c", new TransformSpec(TransformType.DateFormat)));

        var result = PayloadBuilder.Build(mapping, Account,
            Row(("CustomerId", 1), ("CompanyName", "Contoso"), ("Opened", new DateTime(1500, 1, 1))));

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "DATE_OUT_OF_RANGE");
    }

    [Fact]
    public void Missing_external_id_fails_the_row()
    {
        var mapping = Map(R("CustomerId", "SourceId__c"), R("CompanyName", "Name"));

        var result = PayloadBuilder.Build(mapping, Account, Row(("CustomerId", null), ("CompanyName", "Contoso")));

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "EXTERNAL_ID_NULL");
    }

    [Fact]
    public void Missing_required_value_fails_the_row()
    {
        var mapping = Map(R("CustomerId", "SourceId__c"), R("CompanyName", "Name", Trim));

        var result = PayloadBuilder.Build(mapping, Account, Row(("CustomerId", 1), ("CompanyName", "   ")));

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "REQUIRED_VALUE_NULL" && i.TargetField == "Name");
    }

    [Fact]
    public void Value_outside_a_restricted_picklist_fails_the_row()
    {
        var restricted = Account with
        {
            Fields = Account.Fields.Select(f => f.Name == "Type" ? f with { RestrictedPicklist = true } : f).ToList()
        };
        var mapping = Map(R("CustomerId", "SourceId__c"), R("CompanyName", "Name"), R("Kind", "Type"));

        var result = PayloadBuilder.Build(mapping, restricted,
            Row(("CustomerId", 1), ("CompanyName", "Contoso"), ("Kind", "Other")));

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "PICKLIST_VALUE_INVALID");
    }

    [Fact]
    public void Booleans_and_numbers_keep_their_type_and_text_numbers_are_parsed()
    {
        var mapping = Map(R("CustomerId", "SourceId__c"), R("CompanyName", "Name"),
            R("IsActive", "Active__c"), R("Staff", "Employees"));

        var result = PayloadBuilder.Build(mapping, Account,
            Row(("CustomerId", 1), ("CompanyName", "Contoso"), ("IsActive", true), ("Staff", "12")));

        Assert.Equal(true, result.Payload["Active__c"]);
        Assert.Equal(12m, result.Payload["Employees"]);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void Text_that_is_not_a_number_fails_the_row()
    {
        var mapping = Map(R("CustomerId", "SourceId__c"), R("CompanyName", "Name"), R("Staff", "Employees"));

        var result = PayloadBuilder.Build(mapping, Account,
            Row(("CustomerId", 1), ("CompanyName", "Contoso"), ("Staff", "many")));

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "TYPE_CONVERSION");
    }

    [Fact]
    public void Unmapped_columns_are_not_in_the_payload()
    {
        var mapping = Map(R("CustomerId", "SourceId__c"), R("CompanyName", "Name"), R("InternalNotes", null));

        var result = PayloadBuilder.Build(mapping, Account,
            Row(("CustomerId", 1), ("CompanyName", "Contoso"), ("InternalNotes", "secret")));

        Assert.DoesNotContain("InternalNotes", result.Payload.Keys);
        Assert.Equal(2, result.Payload.Count);
    }
}
