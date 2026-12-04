using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;

namespace CrmSync.Application.Abstractions;

/// <summary>
/// Saves mappings in sync.FieldMapping, sync.MappingRule and sync.PromptSession.
/// Every method that changes data is one transaction.
/// </summary>
public interface IMappingStore
{
    /// <summary>Saves a new Draft with the next version number for its source table and object.</summary>
    Task<StoredMapping> CreateVersionAsync(NewMappingVersion version, CancellationToken ct = default);

    Task<StoredMapping?> GetAsync(Guid mappingId, CancellationToken ct = default);

    Task<IReadOnlyList<MappingHeader>> ListAsync(MappingFilter filter, CancellationToken ct = default);

    /// <summary>The prompt timeline across all versions of the same source table and object.</summary>
    Task<IReadOnlyList<PromptHistoryItem>> GetPromptsAsync(Guid mappingId, CancellationToken ct = default);

    /// <summary>
    /// Accept, edit or reject one rule. Only a Draft or Validated mapping can change;
    /// an edit or a reject sends a Validated mapping back to Draft.
    /// </summary>
    Task<StoredMapping> UpdateRuleAsync(Guid mappingId, long ruleId, RuleEdit edit, CancellationToken ct = default);

    /// <summary>Moves Draft to Validated or back. Returns false if the mapping was not in the "from" state. Approval has its own method.</summary>
    Task<bool> TrySetStatusAsync(Guid mappingId, MappingStatus from, MappingStatus to, CancellationToken ct = default);

    /// <summary>
    /// Approves a Validated mapping and retires the earlier Approved version, in one transaction.
    /// Throws MappingConflictException if the mapping is not Validated or a newer version is already Approved.
    /// </summary>
    Task<StoredMapping> ApproveAsync(Guid mappingId, string approvedBy, CancellationToken ct = default);
}