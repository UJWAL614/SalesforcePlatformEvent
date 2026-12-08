using CrmSync.Application.Sync;
using CrmSync.Domain.Schema;

namespace CrmSync.Application.Abstractions;

/// <summary>What to read. Columns must exist in Source; the key and the rowversion column are always added.</summary>
public sealed record SourceRowQuery(
    SchemaObject Source,
    IReadOnlyCollection<string> Columns,
    PushFilter Filter,
    int Limit);

/// <summary>Reads rows of an allow-listed source table, oldest change first (by rowversion, else by key).</summary>
public interface ISourceRowReader
{
    Task<IReadOnlyList<SourceRow>> ReadAsync(SourceRowQuery query, CancellationToken ct = default);
}
