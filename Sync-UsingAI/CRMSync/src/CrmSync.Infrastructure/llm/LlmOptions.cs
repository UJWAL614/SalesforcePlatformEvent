namespace CrmSync.Infrastructure.Llm;

public sealed class LlmOptions
{
    public const string SectionName = "Llm";

    public string Provider { get; set; } = "Ollama";
    public string BaseUrl { get; set; } = "http://localhost:11434";

    /// <summary>Any model you have pulled, for example "llama3.1:8b" or "qwen2.5:7b". Check with: ollama list</summary>
    public string Model { get; set; } = "llama3.1:8b";

    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>
    /// Ollama's default context is small and it silently cuts a longer prompt.
    /// The prompt lists every writable Salesforce field, so ask for more.
    /// </summary>
    public int NumCtx { get; set; } = 8192;
}