using CrmSync.Domain.Mapping;

namespace CrmSync.Application.Mapping;

/// <summary>One row of sync.FieldMapping: a single version of the mapping for a source table and Salesforce object.</summary>
public sealed record MappingHeader(
    Guid MappingId,
    string SourceTable,
    string TargetObject,
    string ExternalIdField,
    int Version,
    MappingStatus Status,
    string GeneratedBy,
    string? LlmModel,
    string? ApprovedBy,
    DateTime? ApprovedAt,
    DateTime CreatedAt);

/// <summary>A saved rule with the id the UI uses to accept, edit or reject it.</summary>
public sealed record StoredRule(
    long RuleId,
    MappingRuleDraft Rule,
    string ReviewStatus,
    bool ChangedByRefine);

/// <summary>A mapping version with its rules. Columns that are not mapped are kept in UnmappedColumns.</summary>
public sealed record StoredMapping(
    MappingHeader Header,
    IReadOnlyList<StoredRule> Rules,
    IReadOnlyList<string> UnmappedColumns)
{
    /// <summary>
    /// The mapping as the validator and the sync engine see it. A rejected rule counts as an
    /// unmapped column, so rejecting the rule for a required field shows up as a validation error.
    /// </summary>
    public MappingDraft ToDraft()
    {
        var active = Rules
            .Where(r => r.ReviewStatus != Domain.Mapping.ReviewStatus.Rejected)
            .Select(r => r.Rule)
            .ToList();

        var unmapped = UnmappedColumns
            .Concat(Rules.Where(r => r.ReviewStatus == Domain.Mapping.ReviewStatus.Rejected).Select(r => r.Rule.SourceColumn))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new MappingDraft(Header.SourceTable, Header.TargetObject, Header.ExternalIdField, active, unmapped);
    }
}

/// <summary>Input for saving a new Draft version. ChangedColumns marks the rules a refine changed.</summary>
public sealed record NewMappingVersion(
    MappingDraft Draft,
    string GeneratedBy,            // "LLM" or "Manual"
    string? LlmModel,
    string CreatedBy,
    string? PromptKind,            // "Generate", "Refine" or null (no PromptSession row)
    string? Instruction,
    IReadOnlySet<string>? ChangedColumns);

public enum RuleAction
{
    Accept,
    Edit,
    Reject
}

/// <summary>One reviewer action on a rule. For Edit, a null TargetField or Transform keeps the current value.</summary>
public sealed record RuleEdit(RuleAction Action, string? TargetField = null, TransformSpec? Transform = null);

public sealed record MappingFilter(
    string? SourceTable = null,
    string? TargetObject = null,
    MappingStatus? Status = null,
    int Page = 1,
    int PageSize = 50);

/// <summary>One entry of the prompt history timeline ("v1 generated, v2 refined: ...").</summary>
public sealed record PromptHistoryItem(
    Guid MappingId,
    int Version,
    string Kind,
    string? Instruction,
    string CreatedBy,
    DateTime CreatedAt,
    string? LlmModel);

/// <summary>The mapping or rule does not exist. The API returns 404.</summary>
public sealed class MappingNotFoundException : Exception
{
    public MappingNotFoundException(string message) : base(message) { }
}

/// <summary>The action is not allowed in the mapping's current state. The API returns 409.</summary>
public sealed class MappingConflictException : Exception
{
    public MappingConflictException(string message) : base(message) { }
}