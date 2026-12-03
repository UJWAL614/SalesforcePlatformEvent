namespace CrmSync.Domain.Mapping;

/// <summary>The only transforms the LLM may use (design document, section 11).</summary>
public enum TransformType
{
    None,
    Trim,
    DateFormat,
    PicklistMap,
    Concat,
    Default,
    Truncate
}

/// <summary>A transform and its settings: Map for PicklistMap, Value for Default, Separator for Concat.</summary>
public sealed record TransformSpec(
    TransformType Type = TransformType.None,
    IReadOnlyDictionary<string, string>? Map = null,
    string? Value = null,
    string? Separator = null);

/// <summary>One rule: a source column, its target field (null = unmapped), the transform and the LLM's confidence.</summary>
public sealed record MappingRuleDraft(
    string SourceColumn,
    string? TargetField,
    TransformSpec Transform,
    decimal Confidence,
    string? Reason);

/// <summary>The mapping JSON shape: the LLM output and the API shape (design document, section 10).</summary>
public sealed record MappingDraft(
    string SourceTable,
    string TargetObject,
    string ExternalIdField,
    IReadOnlyList<MappingRuleDraft> Rules,
    IReadOnlyList<string> UnmappedColumns);