using CrmSync.Application.Abstractions;

namespace CrmSync.Application.Sync;

public enum PushMode
{
    /// <summary>Read, map, hash and Apex-validate; write nothing. First in the list so it is the safe default.</summary>
    DryRun,

    /// <summary>Only rows changed since the stored watermark.</summary>
    Incremental,

    /// <summary>Every row (unchanged ones are still skipped by their hash).</summary>
    Full
}

public sealed record PushRunCommand(
    Guid MappingId,
    PushMode Mode,
    PushFilter Filter,
    string RequestedBy,
    Guid CorrelationId,
    string TriggeredBy = "Manual");

public sealed record PushJob(Guid RunId, PushRunCommand Command);

public sealed record RunDetails(SyncRunRecord Run, IReadOnlyList<SyncErrorRecord> Errors);

public sealed class PushRunOptions
{
    /// <summary>Rows per batch. Salesforce's Composite API takes at most 200 records per call.</summary>
    public int BatchSize { get; set; } = 200;

    /// <summary>Call the Apex validation endpoint before writing. Turn off only if the Apex classes are not deployed.</summary>
    public bool UseApexValidation { get; set; } = true;

    /// <summary>A record that failed for a transient reason (for example a row lock) is due for retry after this long.</summary>
    public TimeSpan TransientRetryDelay { get; set; } = TimeSpan.FromMinutes(5);
}
