namespace CrmSync.Application.Abstractions;

/// <summary>One chat message. Role is "system", "user" or "assistant".</summary>
public sealed record LlmMessage(string Role, string Content)
{
    public static LlmMessage System(string content) => new("system", content);
    public static LlmMessage User(string content) => new("user", content);
    public static LlmMessage Assistant(string content) => new("assistant", content);
}

public sealed record LlmResponse(string Content, string Model, int DurationMs);

/// <summary>The LLM could not be reached or did not answer in time. The API turns this into a toast with the correlation ID.</summary>
public sealed class LlmUnavailableException : Exception
{
    public bool IsTimeout { get; }

    public LlmUnavailableException(string message, bool isTimeout = false, Exception? inner = null)
        : base(message, inner)
    {
        IsTimeout = isTimeout;
    }
}

/// <summary>
/// One interface in front of any model (Ollama now, a hosted model later).
/// The model has no tools: it only returns text, which the caller parses and validates.
/// </summary>
public interface ILlmClient
{
    string Provider { get; }

    /// <summary>Sends the messages with temperature 0 and JSON mode, and returns the raw reply text.</summary>
    Task<LlmResponse> CompleteJsonAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default);
}