using CrmSync.Application.Abstractions;
using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;

namespace CrmSync.Application.Sync;

public sealed class PushService : IPushService
{
    public const int MaxPreviewRows = 10;

    private readonly IMappingStore _store;
    private readonly ISourceSchemaReader _source;
    private readonly ISalesforceSchemaReader _target;
    private readonly ISourceRowReader _rows;
    private readonly IMappingValidator _validator;

    public PushService(
        IMappingStore store,
        ISourceSchemaReader source,
        ISalesforceSchemaReader target,
        ISourceRowReader rows,
        IMappingValidator validator)
    {
        _store = store;
        _source = source;
        _target = target;
        _rows = rows;
        _validator = validator;
    }

    public async Task<PushPreview> PreviewAsync(PushPreviewCommand command, CancellationToken ct = default)
    {
        var mapping = await _store.GetAsync(command.MappingId, ct)
                      ?? throw new MappingNotFoundException($"Mapping {command.MappingId} was not found.");

        // Design document, section 10: previews and dry runs are allowed only on Validated or Approved mappings.
        if (mapping.Header.Status is not (MappingStatus.Validated or MappingStatus.Approved))
            throw new MappingConflictException(
                $"Version {mapping.Header.Version} is {mapping.Header.Status}. A preview needs a Validated or Approved mapping.");

        var draft = mapping.ToDraft();

        var sourceTask = _source.ReadAsync(mapping.Header.SourceTable, ct);
        var targetTask = _target.ReadAsync(mapping.Header.TargetObject, ct);
        await Task.WhenAll(sourceTask, targetTask);
        var source = await sourceTask;
        var target = await targetTask;

        if (source.KeyField is null)
            throw new ArgumentException($"'{source.Name}' needs a single-column primary key to be synced.");

        var validation = _validator.Validate(draft, source, target);

        // Only columns that still exist are read; a missing one is already reported in validation.
        var existing = source.Fields.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var columns = draft.Rules
            .Where(r => r.TargetField is not null && existing.Contains(r.SourceColumn))
            .Select(r => r.SourceColumn)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var limit = Math.Clamp(command.Limit <= 0 ? MaxPreviewRows : command.Limit, 1, MaxPreviewRows);

        var rows = await _rows.ReadAsync(new SourceRowQuery(source, columns, command.Filter, limit), ct);

        var records = rows
            .Select(row => PayloadBuilder.Build(draft, target, row))
            .Select(p => new PreviewRecord(p.SourceKey, PayloadMasker.Mask(p.Payload, target), p.Issues))
            .ToList();

        return new PushPreview(mapping.Header.MappingId, mapping.Header.Version, mapping.Header.Status, records, validation.Issues);
    }
}
