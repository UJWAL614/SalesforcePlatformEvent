using CrmSync.Application.Sync;

namespace CrmSync.Application.Abstractions;

/// <summary>Runs are executed one at a time by a background worker that reads this queue.</summary>
public interface IPushJobQueue
{
    ValueTask EnqueueAsync(PushJob job, CancellationToken ct = default);
}

/// <summary>Dry run, incremental push and full push (design document, section 6 and "Push rules" in section 11).</summary>
public interface IPushRunService
{
    /// <summary>
    /// Checks the mapping, creates a Running SyncRun and queues the work. Returns the run ID straight away;
    /// the caller polls GetRunAsync. 409 if the mapping is not allowed for the mode or a run is already going.
    /// </summary>
    Task<Guid> StartAsync(PushRunCommand command, CancellationToken ct = default);

    /// <summary>Does the work of one queued run. Called by the background worker; never throws for a failed run.</summary>
    Task ExecuteAsync(PushJob job, CancellationToken ct = default);

    Task<RunDetails> GetRunAsync(Guid runId, CancellationToken ct = default);

    Task<IReadOnlyList<SyncRunRecord>> ListRunsAsync(RunFilter filter, CancellationToken ct = default);
}
