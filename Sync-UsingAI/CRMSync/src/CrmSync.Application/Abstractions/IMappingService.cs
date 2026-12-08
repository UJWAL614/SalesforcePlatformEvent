using CrmSync.Application.Mapping;

namespace CrmSync.Application.Abstractions;

public sealed record GenerateMappingCommand(
    string SourceTable,
    string TargetObject,
    string? Instruction,
    string RequestedBy,
    Guid CorrelationId);

public sealed record RefineMappingCommand(
    Guid MappingId,
    string Instruction,
    string RequestedBy,
    Guid CorrelationId);

/// <summary>A mapping with its current validation result. ChangedRuleIds is filled after a refine.</summary>
public sealed record MappingResult(
    StoredMapping Mapping,
    ValidationResult Validation,
    IReadOnlyList<long> ChangedRuleIds);

/// <summary>
/// The use cases behind the /mappings endpoints. The API only calls this; it never touches the
/// LLM, the schema readers or the database directly.
/// </summary>
public interface IMappingService
{
    Task<IReadOnlyList<MappingHeader>> ListAsync(MappingFilter filter, CancellationToken ct = default);

    Task<MappingResult> GenerateAsync(GenerateMappingCommand command, CancellationToken ct = default);

    Task<MappingResult> RefineAsync(RefineMappingCommand command, CancellationToken ct = default);

    /// <summary>The mapping with a fresh validation against the live schemas.</summary>
    Task<MappingResult> GetAsync(Guid mappingId, CancellationToken ct = default);

    Task<MappingResult> EditRuleAsync(Guid mappingId, long ruleId, RuleEdit edit, CancellationToken ct = default);

    /// <summary>Re-runs validation; a Draft with no errors becomes Validated, a Validated one with errors goes back to Draft.</summary>
    Task<MappingResult> ValidateAsync(Guid mappingId, CancellationToken ct = default);

    /// <summary>Approves the mapping. Throws MappingConflictException (409) if errors remain or another version was approved first.</summary>
    Task<MappingResult> ApproveAsync(Guid mappingId, string approvedBy, CancellationToken ct = default);

    Task<IReadOnlyList<PromptHistoryItem>> GetPromptsAsync(Guid mappingId, CancellationToken ct = default);
}
