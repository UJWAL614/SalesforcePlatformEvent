namespace CrmSync.Application.Abstractions;

/// <summary>Outcome values stored in sync.LlmCallLog.</summary>
public static class LlmOutcome
{
    public const string Ok = "Ok";
    public const string InvalidJson = "InvalidJson";
    public const string ValidationFailed = "ValidationFailed";
    public const string Timeout = "Timeout";
    public const string Unavailable = "Unavailable";
}

public sealed record LlmCallRecord(
    Guid CorrelationId,
    string Provider,
    string Model,
    int DurationMs,
    string Outcome);

/// <summary>Writes one row to sync.LlmCallLog per model call. Never stores prompts or replies.</summary>
public interface ILlmCallLog
{
    Task RecordAsync(LlmCallRecord record, CancellationToken ct = default);
}