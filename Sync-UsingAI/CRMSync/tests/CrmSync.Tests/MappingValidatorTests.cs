using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;
using CrmSync.Domain.Schema;
using Xunit;

namespace CrmSync.Tests;

// Pure unit tests: no database, no Salesforce.
public class MappingValidatorTests
{
    private readonly MappingValidator _validator = new();

    // ---------- test schemas ----------

    private static readonly SchemaObject Source = new("dbo.Customer", new[]
    {
        Src("CustomerId", "int", nullable: false, pk: true),
        Src("CompanyName", "nvarchar", 120, false),
        Src("Status", "char", 1),
        Src("City", "nvarchar", 80),
        Src("InternalNotes", "nvarchar"),
        Src("RowVer", "rowversion", nullable: false)
    }, "CustomerId");

    private static readonly SchemaObject Target = new("Account", new[]
    {
        Sf("Name", "string", 255, required: true),
        Sf("SourceId__c", "string", 80, ext: true),
        Sf("Type", "picklist", 255, picklist: new[] { "Prospect", "Customer - Direct" }),
        Sf("Restricted__c", "picklist", 255, picklist: new[] { "Active", "Inactive" }, restricted: true),
        Sf("BillingCity", "string", 40),
        Sf("LastSyncedAt__c", "datetime"),
        Sf("Id", "id", 18, createable: false, updateable: false)
    }, "SourceId__c");

    private static SchemaField Src(string name, string type, int? len = null, bool nullable = true, bool pk = false) =>
        new(name, name, type, len, nullable, !nullable && !pk, true, true, Array.Empty<string>(), IsPrimaryKey: pk);

    private static SchemaField Sf(string name, string type, int? len = null, bool required = false,
        bool createable = true, bool updateable = true, string[]? picklist = null, bool restricted = false, bool ext = false) =>
        new(name, name, type, len, !required, required, createable, updateable,
            picklist ?? Array.Empty<string>(), IsExternalId: ext, RestrictedPicklist: restricted);

    // ---------- test drafts ----------

    private static MappingRuleDraft Rule(string col, string? target, TransformType type = TransformType.None,
        decimal conf = 0.95m, Dictionary<string, string>? map = null) =>
        new(col, target, new TransformSpec(type, map), conf, null);

    private static MappingRuleDraft[] Base => new[]
    {
        Rule("CustomerId", "SourceId__c"),
        Rule("CompanyName", "Name", TransformType.Trim)
    };

    private static MappingDraft Draft(MappingRuleDraft[] rules) =>
        new("dbo.Customer", "Account", "SourceId__c", rules, new[] { "InternalNotes" });

    private static MappingDraft With(params MappingRuleDraft[] extra) =>
        Draft(Base.Concat(extra).ToArray());

    private ValidationResult Run(MappingDraft draft) => _validator.Validate(draft, Source, Target);

    private static bool Has(ValidationResult r, string code, IssueSeverity severity) =>
        r.Issues.Any(i => i.Code == code && i.Severity == severity);

    private static string Describe(ValidationResult r) =>
        string.Join("; ", r.Issues.Select(i => $"{i.Severity} {i.Code}: {i.Message}"));

    // ---------- tests ----------

    [Fact]
    public void Valid_mapping_has_no_errors()
    {
        var r = Run(With(
            Rule("Status", "Type", TransformType.PicklistMap, map: new() { ["P"] = "Prospect" }),
            Rule("City", "BillingCity", TransformType.Truncate)));

        Assert.True(r.IsValid, Describe(r));
    }

    [Fact]
    public void Rejects_invented_target_field()
    {
        var r = Run(With(Rule("City", "Invented__c")));
        Assert.True(Has(r, "TARGET_FIELD_NOT_FOUND", IssueSeverity.Error));
        Assert.False(r.IsValid);
    }

    [Fact]
    public void Rejects_unknown_source_column()
    {
        var r = Run(With(Rule("Nope", "BillingCity")));
        Assert.True(Has(r, "SOURCE_COLUMN_NOT_FOUND", IssueSeverity.Error));
    }

    [Fact]
    public void Rejects_missing_external_id_rule()
    {
        var r = Run(Draft(new[] { Rule("CompanyName", "Name") }));
        Assert.True(Has(r, "EXTERNAL_ID_NOT_MAPPED", IssueSeverity.Error));
    }

    [Fact]
    public void Rejects_external_id_not_mapped_from_primary_key()
    {
        var r = Run(Draft(new[] { Rule("Status", "SourceId__c"), Rule("CompanyName", "Name") }));
        Assert.True(Has(r, "EXTERNAL_ID_NOT_PRIMARY_KEY", IssueSeverity.Error));
    }

    [Fact]
    public void Rejects_missing_required_field()
    {
        var r = Run(Draft(new[] { Rule("CustomerId", "SourceId__c") }));
        Assert.True(Has(r, "REQUIRED_FIELD_MISSING", IssueSeverity.Error));
    }

    [Fact]
    public void Rejects_two_columns_to_one_field_unless_all_use_concat()
    {
        var bad = Run(With(Rule("City", "Name")));
        Assert.True(Has(bad, "DUPLICATE_TARGET", IssueSeverity.Error));

        var good = Run(Draft(new[]
        {
            Rule("CustomerId", "SourceId__c"),
            Rule("CompanyName", "Name", TransformType.Concat),
            Rule("City", "Name", TransformType.Concat)
        }));
        Assert.False(good.Issues.Any(i => i.Code == "DUPLICATE_TARGET"), Describe(good));
    }

    [Fact]
    public void Low_confidence_is_a_warning_and_does_not_block()
    {
        var r = Run(With(Rule("City", "BillingCity", TransformType.Truncate, conf: 0.5m)));
        Assert.True(Has(r, "LOW_CONFIDENCE", IssueSeverity.Warning));
        Assert.True(r.IsValid, Describe(r));
    }

    [Fact]
    public void Rejects_picklist_map_without_entries()
    {
        var r = Run(With(Rule("Status", "Type", TransformType.PicklistMap)));
        Assert.True(Has(r, "MISSING_MAP", IssueSeverity.Error));
    }

    [Fact]
    public void Restricted_picklist_rejects_invalid_value_and_needs_a_map()
    {
        var invalid = Run(With(Rule("Status", "Restricted__c", TransformType.PicklistMap, map: new() { ["A"] = "Bogus" })));
        Assert.True(Has(invalid, "PICKLIST_VALUE_INVALID", IssueSeverity.Error));

        var noMap = Run(With(Rule("Status", "Restricted__c")));
        Assert.True(Has(noMap, "PICKLIST_NEEDS_MAP", IssueSeverity.Error));
    }

    [Fact]
    public void Unrestricted_picklist_unknown_value_is_only_a_warning()
    {
        var r = Run(With(Rule("Status", "Type", TransformType.PicklistMap, map: new() { ["A"] = "Customer" })));
        Assert.True(Has(r, "PICKLIST_VALUE_UNKNOWN", IssueSeverity.Warning));
        Assert.True(r.IsValid, Describe(r));
    }

    [Fact]
    public void Rejects_read_only_target_field()
    {
        var r = Run(With(Rule("City", "Id")));
        Assert.True(Has(r, "FIELD_NOT_WRITABLE", IssueSeverity.Error));
    }

    [Fact]
    public void Longer_source_column_warns_unless_truncate_is_used()
    {
        var warn = Run(With(Rule("City", "BillingCity")));
        Assert.True(Has(warn, "LENGTH_MAY_EXCEED", IssueSeverity.Warning));
        Assert.True(warn.IsValid, Describe(warn));

        var ok = Run(With(Rule("City", "BillingCity", TransformType.Truncate)));
        Assert.False(ok.Issues.Any(i => i.Code == "LENGTH_MAY_EXCEED"));
    }

    [Fact]
    public void Text_to_date_needs_a_dateformat_transform()
    {
        var bad = Run(With(Rule("City", "LastSyncedAt__c")));
        Assert.True(Has(bad, "TYPE_INCOMPATIBLE", IssueSeverity.Error));

        var good = Run(With(Rule("City", "LastSyncedAt__c", TransformType.DateFormat)));
        Assert.False(good.Issues.Any(i => i.Code == "TYPE_INCOMPATIBLE"), Describe(good));
    }

    [Fact]
    public void Warns_about_unaccounted_columns_but_ignores_rowversion()
    {
        var r = Run(Draft(Base)); // Status and City have no rule; InternalNotes is listed as unmapped

        Assert.True(r.Issues.Any(i => i.Code == "COLUMN_NOT_ACCOUNTED" && i.SourceColumn == "Status"));
        Assert.False(r.Issues.Any(i => i.Code == "COLUMN_NOT_ACCOUNTED" && i.SourceColumn == "RowVer"));
        Assert.False(r.Issues.Any(i => i.Code == "COLUMN_NOT_ACCOUNTED" && i.SourceColumn == "InternalNotes"));
    }

    [Fact]
    public void Errors_are_listed_before_warnings()
    {
        var r = Run(With(Rule("City", "Invented__c")));
        var firstWarning = r.Issues.ToList().FindIndex(i => i.Severity == IssueSeverity.Warning);
        var lastError = r.Issues.ToList().FindLastIndex(i => i.Severity == IssueSeverity.Error);
        Assert.True(firstWarning == -1 || lastError < firstWarning);
    }
}