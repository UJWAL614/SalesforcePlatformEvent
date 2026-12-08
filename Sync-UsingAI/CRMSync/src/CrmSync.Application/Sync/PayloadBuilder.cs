using System.Globalization;
using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;
using CrmSync.Domain.Schema;

namespace CrmSync.Application.Sync;

/// <summary>
/// Applies an approved mapping to one source row and returns the Salesforce payload (design document, section 11).
/// Pure logic: no database, no Salesforce. A problem with a value is returned as an issue on that row;
/// a row with an error is never sent, and one bad row never stops the others.
/// </summary>
public static class PayloadBuilder
{
    // Salesforce cannot store dates outside this range.
    private static readonly DateTime MinDate = new(1700, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime MaxDate = new(4000, 12, 31, 23, 59, 59, DateTimeKind.Utc);

    private enum Kind { Text, Number, Bool, Date, DateTime, Other }

    public static PayloadResult Build(MappingDraft mapping, SchemaObject target, SourceRow row)
    {
        var targets = target.Fields.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var values = new Dictionary<string, object?>(row.Values, StringComparer.OrdinalIgnoreCase);
        var issues = new List<ValidationIssue>();
        var payload = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        var groups = mapping.Rules
            .Where(r => r.TargetField is not null)
            .GroupBy(r => r.TargetField!, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            var rules = group.ToList();

            if (!targets.TryGetValue(group.Key, out var field))
            {
                Add(issues, IssueSeverity.Error, "TARGET_FIELD_NOT_FOUND",
                    $"Target field '{group.Key}' does not exist on the Salesforce object.", rules[0]);
                continue;
            }

            object? value;
            var concat = rules.Where(r => r.Transform.Type == TransformType.Concat).ToList();

            if (concat.Count > 0)
            {
                value = JoinColumns(concat, values);
            }
            else
            {
                var rule = rules[0];
                values.TryGetValue(rule.SourceColumn, out var raw);
                value = ApplyTransform(rule, raw, field, issues);
            }

            var finalValue = ToSalesforceValue(value, field, mapping.ExternalIdField, rules[0], issues);
            payload[field.Name] = finalValue;
        }

        return new PayloadResult(row.Key, payload, issues);
    }

    // ---------- transforms ----------

    private static object? ApplyTransform(MappingRuleDraft rule, object? value, SchemaField target, List<ValidationIssue> issues)
    {
        var t = rule.Transform;

        switch (t.Type)
        {
            case TransformType.Trim:
                return value is string s ? EmptyToNull(s.Trim()) : value;

            case TransformType.Default:
                return value is null || value is string { Length: 0 } ? t.Value : value;

            case TransformType.Truncate:
                if (value is string text && target.Length is int max && text.Length > max)
                {
                    Add(issues, IssueSeverity.Warning, "TRUNCATED",
                        $"'{rule.SourceColumn}' was cut from {text.Length} to {max} characters for '{target.Name}'.", rule);
                    return text[..max];
                }
                return value;

            case TransformType.PicklistMap:
                return MapPicklist(rule, value, issues);

            case TransformType.DateFormat:
                // The conversion itself is done in ToSalesforceValue, which knows the target type.
                return value;

            default: // None and Concat (handled by the caller)
                return value;
        }
    }

    private static object? MapPicklist(MappingRuleDraft rule, object? value, List<ValidationIssue> issues)
    {
        if (value is null) return null;

        var code = Convert.ToString(value, CultureInfo.InvariantCulture)!.Trim();
        var map = rule.Transform.Map;

        if (map is not null)
        {
            if (map.TryGetValue(code, out var exact)) return exact;

            var loose = map.FirstOrDefault(kv => string.Equals(kv.Key, code, StringComparison.OrdinalIgnoreCase));
            if (loose.Key is not null) return loose.Value;
        }

        // The design document: an unmapped code fails the record.
        Add(issues, IssueSeverity.Error, "PICKLIST_CODE_UNMAPPED",
            $"The value '{code}' in '{rule.SourceColumn}' has no entry in the picklist map for '{rule.TargetField}'.", rule);
        return null;
    }

    // Concat: join the columns in rule order with the separator, skipping nulls and empty values.
    private static object? JoinColumns(List<MappingRuleDraft> rules, Dictionary<string, object?> values)
    {
        var separator = rules.Select(r => r.Transform.Separator).FirstOrDefault(s => s is not null) ?? " ";

        var parts = rules
            .Select(r => values.TryGetValue(r.SourceColumn, out var v) ? Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim() : null)
            .Where(p => !string.IsNullOrEmpty(p))
            .ToList();

        return parts.Count == 0 ? null : string.Join(separator, parts);
    }

    // ---------- final value for Salesforce ----------

    private static object? ToSalesforceValue(
        object? value, SchemaField field, string externalIdField, MappingRuleDraft rule, List<ValidationIssue> issues)
    {
        var kind = KindOf(field.DataType);
        object? result = value;

        if (value is not null)
        {
            switch (kind)
            {
                case Kind.Text:
                    result = value is string ? value : ToText(value);
                    break;

                case Kind.Number:
                    result = ToNumber(value, field, rule, issues);
                    break;

                case Kind.Bool:
                    result = ToBool(value, field, rule, issues);
                    break;

                case Kind.Date:
                case Kind.DateTime:
                    result = ToDate(value, kind, field, rule, issues);
                    break;
            }
        }

        if (result is string str)
        {
            if (field.Length is int length && kind == Kind.Text && str.Length > length)
                Add(issues, IssueSeverity.Error, "STRING_TOO_LONG",
                    $"The value for '{field.Name}' is {str.Length} characters; the field holds {length}. Use a Truncate transform or shorten the source data.", rule);

            if (field.DataType == "picklist" && field.RestrictedPicklist && field.PicklistValues.Count > 0
                && !field.PicklistValues.Contains(str, StringComparer.Ordinal))
                Add(issues, IssueSeverity.Error, "PICKLIST_VALUE_INVALID",
                    $"'{str}' is not an allowed value of the restricted picklist '{field.Name}'.", rule);
        }

        var isKey = string.Equals(field.Name, externalIdField, StringComparison.OrdinalIgnoreCase);
        if (result is null && isKey)
            Add(issues, IssueSeverity.Error, "EXTERNAL_ID_NULL",
                $"The External ID '{field.Name}' has no value, so Salesforce cannot match the record.", rule);
        else if (result is null && field.Required && !issues.Any(i => i.TargetField == field.Name && i.Severity == IssueSeverity.Error))
            Add(issues, IssueSeverity.Error, "REQUIRED_VALUE_NULL",
                $"'{field.Name}' is required in Salesforce but this row has no value for it.", rule);

        return result;
    }

    private static string ToText(object value) => value switch
    {
        bool b => b ? "true" : "false",
        DateTime d => d.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    private static object? ToNumber(object value, SchemaField field, MappingRuleDraft rule, List<ValidationIssue> issues)
    {
        switch (value)
        {
            case byte or short or int or long or decimal or float or double:
                return value;
            case bool b:
                return b ? 1 : 0;
            case string s when decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d):
                return d;
            default:
                Add(issues, IssueSeverity.Error, "TYPE_CONVERSION",
                    $"The value '{value}' is not a number, but '{field.Name}' is {field.DataType}.", rule);
                return null;
        }
    }

    private static object? ToBool(object value, SchemaField field, MappingRuleDraft rule, List<ValidationIssue> issues)
    {
        switch (value)
        {
            case bool:
                return value;
            case byte or short or int or long:
                return Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0;
            case string s:
                switch (s.Trim().ToLowerInvariant())
                {
                    case "true" or "1" or "y" or "yes": return true;
                    case "false" or "0" or "n" or "no": return false;
                }
                break;
        }

        Add(issues, IssueSeverity.Error, "TYPE_CONVERSION",
            $"The value '{value}' is not true or false, but '{field.Name}' is a checkbox.", rule);
        return null;
    }

    // Dates go to Salesforce as ISO 8601 text. A date field gets yyyy-MM-dd, a date/time field gets UTC.
    private static object? ToDate(object value, Kind kind, SchemaField field, MappingRuleDraft rule, List<ValidationIssue> issues)
    {
        DateTime date;

        switch (value)
        {
            case DateTime d:
                date = d;
                break;
            case DateTimeOffset o:
                date = o.UtcDateTime;
                break;
            case string s when DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture,
                                   DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed):
                date = parsed;
                break;
            default:
                Add(issues, IssueSeverity.Error, "TYPE_CONVERSION",
                    $"The value '{value}' is not a date, but '{field.Name}' is {field.DataType}.", rule);
                return null;
        }

        // SQL Server dates have no zone; they are taken as UTC unless they say they are local.
        date = date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : DateTime.SpecifyKind(date, DateTimeKind.Utc);

        if (date < MinDate || date > MaxDate)
        {
            Add(issues, IssueSeverity.Error, "DATE_OUT_OF_RANGE",
                $"{date:yyyy-MM-dd} is outside the dates Salesforce can store (1700-01-01 to 4000-12-31).", rule);
            return null;
        }

        return kind == Kind.Date
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : date.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    }

    // ---------- helpers ----------

    private static Kind KindOf(string salesforceType) => salesforceType switch
    {
        "string" or "textarea" or "picklist" or "multipicklist" or "combobox" or "phone" or "url" or "email"
            or "id" or "reference" or "encryptedstring" => Kind.Text,
        "int" or "long" or "double" or "currency" or "percent" => Kind.Number,
        "boolean" => Kind.Bool,
        "date" => Kind.Date,
        "datetime" => Kind.DateTime,
        _ => Kind.Other
    };

    private static string? EmptyToNull(string s) => s.Length == 0 ? null : s;

    private static void Add(List<ValidationIssue> issues, IssueSeverity severity, string code, string message, MappingRuleDraft rule) =>
        issues.Add(new ValidationIssue(severity, code, message, rule.SourceColumn, rule.TargetField));
}
