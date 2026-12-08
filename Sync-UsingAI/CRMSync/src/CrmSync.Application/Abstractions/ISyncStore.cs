namespace CrmSync.Application.Abstractions;

public sealed record NewSyncRun(
    Guid RunId, Guid MappingId, string Direction, string Mode,
    string? FilterJson, string TriggeredBy, string RequestedBy);

public sealed record RunCounters(int Read, int Succeeded, int Failed, int Skipped);

public sealed record SyncRunRecord(
    Guid RunId, Guid MappingId, string Direction, string Mode, string? FilterJson,
    DateTime StartedAt, DateTime? EndedAt, string Status,
    int RowsRead, int RowsSucceeded, int RowsFailed, int RowsSkipped,
    string TriggeredBy, string RequestedBy);

public sealed record NewSyncError(
    string SourceKey, string ErrorCode, string ErrorMessage, string? PayloadJson, DateTime? NextRetryAt);

public sealed record SyncErrorRecord(
    long ErrorId, Guid RunId, string SourceKey, string ErrorCode, string ErrorMessage,
    string? PayloadJson, int RetryCount, DateTime? NextRetryAt, string Status);

public sealed record IdMapEntry(string SourceKey, string SalesforceId, byte[] RowHash);

public sealed record RunFilter(string? Direction = null, string? Status = null, int Page = 1, int PageSize = 50);

/// <summary>Saves runs, errors, watermarks and the source-key to Salesforce-Id links in the sync schema.</summary>
public interface ISyncStore
{
    /// <summary>Creates a Running run. Returns false, creating nothing, if a run of the same mapping and direction is already Running.</summary>
    Task<bool> TryCreateRunAsync(NewSyncRun run, CancellationToken ct = default);

    /// <summary>Progress update after each batch; the UI polls this.</summary>
    Task UpdateRunAsync(Guid runId, RunCounters counters, string? filterJson, CancellationToken ct = default);

    Task CompleteRunAsync(Guid runId, string status, RunCounters counters, string? filterJson, CancellationToken ct = default);

    /// <summary>Marks runs left Running by a crash or restart as Failed. Call once at startup. Returns how many.</summary>
    Task<int> AbandonRunningRunsAsync(CancellationToken ct = default);

    Task AddErrorsAsync(Guid runId, IReadOnlyCollection<NewSyncError> errors, CancellationToken ct = default);

    Task<SyncRunRecord?> GetRunAsync(Guid runId, CancellationToken ct = default);

    Task<IReadOnlyList<SyncRunRecord>> ListRunsAsync(RunFilter filter, CancellationToken ct = default);

    /// <summary>The first 200 errors of a run.</summary>
    Task<IReadOnlyList<SyncErrorRecord>> GetErrorsAsync(Guid runId, CancellationToken ct = default);

    Task<byte[]?> GetWatermarkAsync(Guid mappingId, string direction, CancellationToken ct = default);

    Task SetWatermarkAsync(Guid mappingId, string direction, byte[] rowVersion, CancellationToken ct = default);

    Task<IReadOnlyDictionary<string, IdMapEntry>> GetIdMapAsync(
        string sourceTable, string salesforceObject, IReadOnlyCollection<string> sourceKeys, CancellationToken ct = default);

    Task SaveIdMapAsync(
        string sourceTable, string salesforceObject, IReadOnlyCollection<IdMapEntry> entries, CancellationToken ct = default);
}
