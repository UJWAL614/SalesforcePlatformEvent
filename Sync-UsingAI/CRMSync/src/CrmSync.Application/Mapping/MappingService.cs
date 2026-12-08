using CrmSync.Application.Abstractions;
using CrmSync.Domain.Mapping;
using CrmSync.Domain.Schema;

namespace CrmSync.Application.Mapping;

public sealed class MappingService : IMappingService
{
    // MVP scope (design document, section 1): Account and Contact only.
    private static readonly string[] AllowedTargets = { "Account", "Contact" };

    private readonly ISourceSchemaReader _source;
    private readonly ISalesforceSchemaReader _target;
    private readonly IMappingGenerator _generator;
    private readonly IMappingValidator _validator;
    private readonly IMappingStore _store;

    public MappingService(
        ISourceSchemaReader source,
        ISalesforceSchemaReader target,
        IMappingGenerator generator,
        IMappingValidator validator,
        IMappingStore store)
    {
        _source = source;
        _target = target;
        _generator = generator;
        _validator = validator;
        _store = store;
    }

    public Task<IReadOnlyList<MappingHeader>> ListAsync(MappingFilter filter, CancellationToken ct = default) =>
        _store.ListAsync(filter, ct);

    public async Task<MappingResult> GenerateAsync(GenerateMappingCommand command, CancellationToken ct = default)
    {
        var targetObject = AllowedTargets.FirstOrDefault(t => string.Equals(t, command.TargetObject?.Trim(), StringComparison.OrdinalIgnoreCase))
                           ?? throw new ArgumentException("Target object must be Account or Contact.", nameof(command));

        if (string.IsNullOrWhiteSpace(command.SourceTable))
            throw new ArgumentException("Source table is required.", nameof(command));

        var (source, target) = await ReadSchemasAsync(command.SourceTable, targetObject, ct);

        var generated = await _generator.GenerateAsync(
            new MappingGenerationRequest(source, target, command.Instruction, command.CorrelationId), ct);

        var saved = await _store.CreateVersionAsync(new NewMappingVersion(
            generated.Draft, "LLM", generated.Model, command.RequestedBy,
            "Generate", command.Instruction, ChangedColumns: null), ct);

        return new MappingResult(saved, generated.Validation, Array.Empty<long>());
    }

    public async Task<MappingResult> RefineAsync(RefineMappingCommand command, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(command.Instruction))
            throw new ArgumentException("A refine needs an instruction.", nameof(command));

        var current = await LoadAsync(command.MappingId, ct);
        var currentDraft = current.ToDraft();

        var (source, target) = await ReadSchemasAsync(current.Header.SourceTable, current.Header.TargetObject, ct);

        var generated = await _generator.GenerateAsync(
            new MappingGenerationRequest(source, target, command.Instruction, command.CorrelationId, currentDraft), ct);

        var changed = ChangedColumns(currentDraft, generated.Draft);

        var saved = await _store.CreateVersionAsync(new NewMappingVersion(
            generated.Draft, "LLM", generated.Model, command.RequestedBy,
            "Refine", command.Instruction, changed), ct);

        var changedIds = saved.Rules.Where(r => r.ChangedByRefine).Select(r => r.RuleId).ToList();
        return new MappingResult(saved, generated.Validation, changedIds);
    }

    public async Task<MappingResult> GetAsync(Guid mappingId, CancellationToken ct = default)
    {
        var mapping = await LoadAsync(mappingId, ct);
        return new MappingResult(mapping, await ValidateLiveAsync(mapping, ct), Array.Empty<long>());
    }

    public async Task<MappingResult> EditRuleAsync(Guid mappingId, long ruleId, RuleEdit edit, CancellationToken ct = default)
    {
        var updated = await _store.UpdateRuleAsync(mappingId, ruleId, edit, ct);
        return new MappingResult(updated, await ValidateLiveAsync(updated, ct), Array.Empty<long>());
    }

    public async Task<MappingResult> ValidateAsync(Guid mappingId, CancellationToken ct = default)
    {
        var mapping = await LoadAsync(mappingId, ct);
        var validation = await ValidateLiveAsync(mapping, ct);
        var status = mapping.Header.Status;

        if (status == MappingStatus.Draft && validation.IsValid)
            await _store.TrySetStatusAsync(mappingId, MappingStatus.Draft, MappingStatus.Validated, ct);
        else if (status == MappingStatus.Validated && !validation.IsValid)
            await _store.TrySetStatusAsync(mappingId, MappingStatus.Validated, MappingStatus.Draft, ct);

        return new MappingResult(await LoadAsync(mappingId, ct), validation, Array.Empty<long>());
    }

    public async Task<MappingResult> ApproveAsync(Guid mappingId, string approvedBy, CancellationToken ct = default)
    {
        var mapping = await LoadAsync(mappingId, ct);

        if (mapping.Header.Status == MappingStatus.Retired)
            throw new MappingConflictException($"Version {mapping.Header.Version} is retired and cannot be approved.");

        // Validate against the live schemas again: a column or field may have changed since the last check.
        var validation = await ValidateLiveAsync(mapping, ct);

        if (mapping.Header.Status == MappingStatus.Approved)
            return new MappingResult(mapping, validation, Array.Empty<long>()); // approving twice is harmless

        if (!validation.IsValid)
            throw new MappingConflictException(
                $"The mapping has {validation.ErrorCount} validation error(s). Fix them before approving.");

        if (mapping.Header.Status == MappingStatus.Draft)
            await _store.TrySetStatusAsync(mappingId, MappingStatus.Draft, MappingStatus.Validated, ct);

        var approved = await _store.ApproveAsync(mappingId, approvedBy, ct);
        return new MappingResult(approved, validation, Array.Empty<long>());
    }

    public async Task<IReadOnlyList<PromptHistoryItem>> GetPromptsAsync(Guid mappingId, CancellationToken ct = default)
    {
        await LoadAsync(mappingId, ct); // 404 if it does not exist
        return await _store.GetPromptsAsync(mappingId, ct);
    }

    // ---------- helpers ----------

    private async Task<StoredMapping> LoadAsync(Guid mappingId, CancellationToken ct) =>
        await _store.GetAsync(mappingId, ct)
        ?? throw new MappingNotFoundException($"Mapping {mappingId} was not found.");

    private async Task<(SchemaObject Source, SchemaObject Target)> ReadSchemasAsync(
        string sourceTable, string targetObject, CancellationToken ct)
    {
        var source = _source.ReadAsync(sourceTable, ct);
        var target = _target.ReadAsync(targetObject, ct);
        await Task.WhenAll(source, target);
        return (await source, await target);
    }

    private async Task<ValidationResult> ValidateLiveAsync(StoredMapping mapping, CancellationToken ct)
    {
        var (source, target) = await ReadSchemasAsync(mapping.Header.SourceTable, mapping.Header.TargetObject, ct);
        return _validator.Validate(mapping.ToDraft(), source, target);
    }

    /// <summary>Source columns whose rule is new or different in the refined mapping.</summary>
    internal static IReadOnlySet<string> ChangedColumns(MappingDraft before, MappingDraft after)
    {
        var old = before.Rules
            .GroupBy(r => r.SourceColumn, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in after.Rules)
        {
            if (!old.TryGetValue(rule.SourceColumn, out var previous) || !SameRule(previous, rule))
                changed.Add(rule.SourceColumn);
        }
        return changed;
    }

    // Confidence and reason are the model's commentary; only a change to the mapping itself counts.
    private static bool SameRule(MappingRuleDraft a, MappingRuleDraft b)
    {
        if (!string.Equals(a.TargetField, b.TargetField, StringComparison.OrdinalIgnoreCase)) return false;

        var x = a.Transform;
        var y = b.Transform;
        if (x.Type != y.Type || x.Value != y.Value || x.Separator != y.Separator) return false;

        var mx = x.Map ?? new Dictionary<string, string>();
        var my = y.Map ?? new Dictionary<string, string>();
        return mx.Count == my.Count && mx.All(kv => my.TryGetValue(kv.Key, out var v) && v == kv.Value);
    }
}
