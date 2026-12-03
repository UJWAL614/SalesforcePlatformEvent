using CrmSync.Application.Abstractions;
using CrmSync.Domain.Mapping;
using CrmSync.Domain.Schema;

namespace CrmSync.Application.Mapping;

public sealed class MappingValidator : IMappingValidator
{
    public const decimal LowConfidenceThreshold = 0.70m;

    private enum Kind { Text, Number, Bool, Date, Time, Other }

    public ValidationResult Validate(MappingDraft draft, SchemaObject source, SchemaObject target)
    {
        var issues = new List<ValidationIssue>();
        var sources = source.Fields.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var targets = target.Fields.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var rule in draft.Rules)
            CheckRule(rule, sources, targets, issues);

        CheckDuplicateTargets(draft, issues);
        CheckRequiredFields(draft, target, issues);
        CheckExternalId(draft, source, targets, issues);
        CheckUnaccountedColumns(draft, source, issues);

        // Errors first; OrderBy is stable, so the order inside each group is kept.
        return new ValidationResult(issues.OrderBy(i => i.Severity).ToList());
    }

    // ---------- per rule ----------

    private static void CheckRule(
        MappingRuleDraft rule,
        Dictionary<string, SchemaField> sources,
        Dictionary<string, SchemaField> targets,
        List<ValidationIssue> issues)
    {
        if (rule.Confidence < 0m || rule.Confidence > 1m)
            Add(issues, IssueSeverity.Error, "CONFIDENCE_OUT_OF_RANGE",
                $"Confidence {rule.Confidence} must be between 0 and 1.", rule);

        if (!sources.TryGetValue(rule.SourceColumn, out var src))
        {
            Add(issues, IssueSeverity.Error, "SOURCE_COLUMN_NOT_FOUND",
                $"Source column '{rule.SourceColumn}' does not exist in the source table.", rule);
            return;
        }

        if (rule.TargetField is null)
            return; // unmapped column: nothing more to check

        if (!targets.TryGetValue(rule.TargetField, out var tgt))
        {
            Add(issues, IssueSeverity.Error, "TARGET_FIELD_NOT_FOUND",
                $"Target field '{rule.TargetField}' does not exist on the Salesforce object.", rule);
            return;
        }

        if (rule.Confidence >= 0m && rule.Confidence < LowConfidenceThreshold)
            Add(issues, IssueSeverity.Warning, "LOW_CONFIDENCE",
                $"Confidence {rule.Confidence:0.00} is below {LowConfidenceThreshold:0.00}; please review.", rule);

        // Push is an upsert, so the field must work for both insert and update.
        if (!tgt.Createable || !tgt.Updateable)
            Add(issues, IssueSeverity.Error, "FIELD_NOT_WRITABLE",
                $"'{tgt.Name}' cannot be written by the integration user (createable={tgt.Createable}, updateable={tgt.Updateable}).", rule);

        var transform = rule.Transform;
        switch (transform.Type)
        {
            case TransformType.PicklistMap:
                CheckPicklistMap(rule, tgt, issues);
                break;

            case TransformType.Concat:
                if (SfKind(tgt.DataType) != Kind.Text)
                    Add(issues, IssueSeverity.Error, "CONCAT_TARGET_NOT_TEXT",
                        $"Concat needs a text target, but '{tgt.Name}' is {tgt.DataType}.", rule);
                break;

            case TransformType.DateFormat:
                var s = SqlKind(src.DataType);
                if ((s != Kind.Text && s != Kind.Date) || SfKind(tgt.DataType) != Kind.Date)
                    Add(issues, IssueSeverity.Error, "TYPE_INCOMPATIBLE",
                        $"DateFormat converts a text or date column to a date field; {src.Name} ({src.DataType}) to {tgt.Name} ({tgt.DataType}) does not fit.", rule);
                break;

            default: // None, Trim, Default, Truncate
                if (transform.Type == TransformType.Default && string.IsNullOrEmpty(transform.Value))
                    Add(issues, IssueSeverity.Error, "MISSING_DEFAULT",
                        "A Default transform needs a value.", rule);

                CheckTypes(rule, src, tgt, issues);
                CheckLength(rule, src, tgt, issues);

                if (tgt.DataType == "picklist" && tgt.RestrictedPicklist)
                    Add(issues, IssueSeverity.Error, "PICKLIST_NEEDS_MAP",
                        $"'{tgt.Name}' is a restricted picklist; use a PicklistMap so only valid values are sent.", rule);
                break;
        }
    }

    private static void CheckPicklistMap(MappingRuleDraft rule, SchemaField tgt, List<ValidationIssue> issues)
    {
        var map = rule.Transform.Map;
        if (map is null || map.Count == 0)
        {
            Add(issues, IssueSeverity.Error, "MISSING_MAP", "A PicklistMap needs at least one entry.", rule);
            return;
        }

        if (SfKind(tgt.DataType) != Kind.Text)
        {
            Add(issues, IssueSeverity.Error, "TYPE_INCOMPATIBLE",
                $"PicklistMap needs a picklist or text target, but '{tgt.Name}' is {tgt.DataType}.", rule);
            return;
        }

        if (tgt.PicklistValues.Count == 0)
            return;

        var allowed = new HashSet<string>(tgt.PicklistValues, StringComparer.Ordinal);
        var unknown = map.Values.Where(v => !allowed.Contains(v)).Distinct().ToList();
        if (unknown.Count == 0)
            return;

        var list = string.Join(", ", unknown.Select(v => $"'{v}'"));
        if (tgt.RestrictedPicklist)
            Add(issues, IssueSeverity.Error, "PICKLIST_VALUE_INVALID",
                $"{list} is not an allowed value of the restricted picklist '{tgt.Name}'.", rule);
        else
            Add(issues, IssueSeverity.Warning, "PICKLIST_VALUE_UNKNOWN",
                $"{list} is not in the current values of '{tgt.Name}'. Salesforce may accept it, but check it.", rule);
    }

    private static void CheckTypes(MappingRuleDraft rule, SchemaField src, SchemaField tgt, List<ValidationIssue> issues)
    {
        var s = SqlKind(src.DataType);
        var t = SfKind(tgt.DataType);

        if (s == Kind.Other || t == Kind.Other)
        {
            Add(issues, IssueSeverity.Warning, "TYPE_UNKNOWN",
                $"Cannot check {src.Name} ({src.DataType}) against {tgt.Name} ({tgt.DataType}).", rule);
            return;
        }

        // Any value can be written as text; otherwise the kinds must match.
        if (t == Kind.Text || s == t)
            return;

        var hint = s == Kind.Text && (t == Kind.Date || t == Kind.Time) ? " Add a DateFormat transform." : "";
        Add(issues, IssueSeverity.Error, "TYPE_INCOMPATIBLE",
            $"{src.Name} ({src.DataType}) cannot be written to {tgt.Name} ({tgt.DataType}).{hint}", rule);
    }

    // A longer column is a warning, not an error: the actual data may still fit.
    // Values that are too long fail at run time and go to SyncError.
    private static void CheckLength(MappingRuleDraft rule, SchemaField src, SchemaField tgt, List<ValidationIssue> issues)
    {
        if (rule.Transform.Type == TransformType.Truncate) return;
        if (SqlKind(src.DataType) != Kind.Text || SfKind(tgt.DataType) != Kind.Text) return;
        if (tgt.Length is not int limit) return;
        if (src.Length is int len && len <= limit) return;

        var from = src.Length?.ToString() ?? "unlimited";
        Add(issues, IssueSeverity.Warning, "LENGTH_MAY_EXCEED",
            $"{src.Name} allows {from} characters but {tgt.Name} holds {limit}. Longer values will fail; add a Truncate transform if cutting them is acceptable.", rule);
    }

    // ---------- whole mapping ----------

    private static void CheckDuplicateTargets(MappingDraft draft, List<ValidationIssue> issues)
    {
        var groups = draft.Rules
            .Where(r => r.TargetField is not null)
            .GroupBy(r => r.TargetField!, StringComparer.OrdinalIgnoreCase);

        foreach (var g in groups)
        {
            if (g.Count() > 1 && !g.All(r => r.Transform.Type == TransformType.Concat))
                issues.Add(new ValidationIssue(IssueSeverity.Error, "DUPLICATE_TARGET",
                    $"'{g.Key}' is mapped from {g.Count()} columns ({string.Join(", ", g.Select(r => r.SourceColumn))}). Use Concat on all of them, or map only one.",
                    TargetField: g.Key));
        }
    }

    private static void CheckRequiredFields(MappingDraft draft, SchemaObject target, List<ValidationIssue> issues)
    {
        var mapped = draft.Rules
            .Where(r => r.TargetField is not null)
            .Select(r => r.TargetField!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var f in target.Fields.Where(f => f.Required && f.Createable))
        {
            if (!mapped.Contains(f.Name))
                issues.Add(new ValidationIssue(IssueSeverity.Error, "REQUIRED_FIELD_MISSING",
                    $"Salesforce requires '{f.Name}', but no rule or default maps to it.", TargetField: f.Name));
        }
    }

    private static void CheckExternalId(
        MappingDraft draft, SchemaObject source, Dictionary<string, SchemaField> targets, List<ValidationIssue> issues)
    {
        if (source.KeyField is null)
        {
            issues.Add(new ValidationIssue(IssueSeverity.Error, "SOURCE_KEY_MISSING",
                "The source table needs a single-column primary key to sync."));
            return;
        }

        if (!targets.TryGetValue(draft.ExternalIdField, out var ext) || !ext.IsExternalId)
        {
            issues.Add(new ValidationIssue(IssueSeverity.Error, "EXTERNAL_ID_INVALID",
                $"'{draft.ExternalIdField}' is not an External ID field on the Salesforce object.",
                TargetField: draft.ExternalIdField));
            return;
        }

        var rule = draft.Rules.FirstOrDefault(r =>
            string.Equals(r.TargetField, draft.ExternalIdField, StringComparison.OrdinalIgnoreCase));

        if (rule is null)
            issues.Add(new ValidationIssue(IssueSeverity.Error, "EXTERNAL_ID_NOT_MAPPED",
                $"The External ID field '{draft.ExternalIdField}' is not mapped.", TargetField: draft.ExternalIdField));
        else if (!string.Equals(rule.SourceColumn, source.KeyField, StringComparison.OrdinalIgnoreCase))
            issues.Add(new ValidationIssue(IssueSeverity.Error, "EXTERNAL_ID_NOT_PRIMARY_KEY",
                $"'{draft.ExternalIdField}' must be mapped from the primary key '{source.KeyField}', not '{rule.SourceColumn}'.",
                rule.SourceColumn, draft.ExternalIdField));
    }

    private static void CheckUnaccountedColumns(MappingDraft draft, SchemaObject source, List<ValidationIssue> issues)
    {
        var accounted = draft.Rules.Select(r => r.SourceColumn)
            .Concat(draft.UnmappedColumns)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var f in source.Fields)
        {
            if (f.DataType == "rowversion" || accounted.Contains(f.Name)) continue;
            issues.Add(new ValidationIssue(IssueSeverity.Warning, "COLUMN_NOT_ACCOUNTED",
                $"Column '{f.Name}' has no rule and is not listed as unmapped.", f.Name));
        }
    }

    // ---------- helpers ----------

    private static void Add(List<ValidationIssue> issues, IssueSeverity severity, string code, string message, MappingRuleDraft rule) =>
        issues.Add(new ValidationIssue(severity, code, message, rule.SourceColumn, rule.TargetField));

    private static Kind SqlKind(string type) => type.ToLowerInvariant() switch
    {
        "nvarchar" or "varchar" or "char" or "nchar" or "text" or "ntext" or "xml" or "uniqueidentifier" => Kind.Text,
        "int" or "bigint" or "smallint" or "tinyint" or "decimal" or "numeric" or "float" or "real" or "money" or "smallmoney" => Kind.Number,
        "bit" => Kind.Bool,
        "date" or "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset" => Kind.Date,
        "time" => Kind.Time,
        _ => Kind.Other
    };

    private static Kind SfKind(string type) => type.ToLowerInvariant() switch
    {
        "string" or "textarea" or "picklist" or "multipicklist" or "phone" or "email" or "url"
            or "id" or "reference" or "combobox" or "encryptedstring" => Kind.Text,
        "int" or "double" or "long" or "currency" or "percent" => Kind.Number,
        "boolean" => Kind.Bool,
        "date" or "datetime" => Kind.Date,
        "time" => Kind.Time,
        _ => Kind.Other
    };
}