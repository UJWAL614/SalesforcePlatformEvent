using CrmSync.Application.Abstractions;
using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;

namespace CrmSync.Api.Contracts;

// ---------- requests ----------

/// <summary>TargetObject is "Account" or "Contact". Instruction is optional free text from the user.</summary>
public sealed record GenerateMappingRequest(string SourceTable, string TargetObject, string? Instruction);

public sealed record RefineMappingRequest(string Instruction);

/// <summary>Action is Accept, Edit or Reject. For Edit, a missing TargetField or Transform keeps the current value.</summary>
public sealed record RuleEditRequest(RuleAction Action, string? TargetField, TransformSpec? Transform);

// ---------- responses ----------

public sealed record ValidationResponse(
    bool IsValid,
    int ErrorCount,
    int WarningCount,
    IReadOnlyList<ValidationIssue> Issues);

public sealed record MappingResponse(
    MappingHeader Header,
    IReadOnlyList<StoredRule> Rules,
    IReadOnlyList<string> UnmappedColumns,
    ValidationResponse Validation,
    IReadOnlyList<long> ChangedRuleIds)
{
    public static MappingResponse From(MappingResult result) => new(
        result.Mapping.Header,
        result.Mapping.Rules,
        result.Mapping.UnmappedColumns,
        new ValidationResponse(
            result.Validation.IsValid,
            result.Validation.ErrorCount,
            result.Validation.WarningCount,
            result.Validation.Issues),
        result.ChangedRuleIds);
}

public sealed record SourcesResponse(
    IReadOnlyList<string> SourceTables,
    IReadOnlyList<string> TargetObjects);
