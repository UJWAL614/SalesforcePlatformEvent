using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CrmSync.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace CrmSync.Infrastructure.Llm;

/// <summary>
/// Talks to a local Ollama server through its REST API (POST /api/chat) with plain HttpClient,
/// so no extra NuGet package is needed. Temperature 0 and JSON mode, as the design document requires.
/// </summary>
public sealed class OllamaLlmClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly LlmOptions _opt;

    public OllamaLlmClient(HttpClient http, IOptions<LlmOptions> options)
    {
        _http = http;
        _opt = options.Value;
    }

    public string Provider => "Ollama";

    public async Task<LlmResponse> CompleteJsonAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
    {
        var body = new ChatRequest
        {
            Model = _opt.Model,
            Messages = messages.Select(m => new ChatMessage { Role = m.Role, Content = m.Content }).ToList(),
            Stream = false,
            Format = "json",
            Options = new ChatOptions { Temperature = 0, NumCtx = _opt.NumCtx }
        };

        var url = _opt.BaseUrl.TrimEnd('/') + "/api/chat";
        var watch = Stopwatch.StartNew();

        // The timeout is per call and separate from the caller's cancellation.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_opt.TimeoutSeconds));

        try
        {
            using var response = await _http.PostAsJsonAsync(url, body, timeout.Token);

            if (!response.IsSuccessStatusCode)
            {
                var text = await response.Content.ReadAsStringAsync(timeout.Token);
                var shortText = text.Length > 300 ? text[..300] : text;

                // Ollama answers 404 when the model has not been pulled.
                var hint = (int)response.StatusCode == 404
                    ? $" Is the model '{_opt.Model}' installed? Run: ollama pull {_opt.Model}"
                    : "";
                throw new LlmUnavailableException(
                    $"Ollama returned {(int)response.StatusCode}: {shortText}{hint}");
            }

            var reply = await response.Content.ReadFromJsonAsync<ChatResponse>(timeout.Token);
            var content = reply?.Message?.Content;

            if (string.IsNullOrWhiteSpace(content))
                throw new LlmUnavailableException("Ollama returned an empty reply.");

            return new LlmResponse(content, reply!.Model ?? _opt.Model, (int)watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LlmUnavailableException(
                $"The model did not answer within {_opt.TimeoutSeconds} seconds.", isTimeout: true);
        }
        catch (HttpRequestException ex)
        {
            throw new LlmUnavailableException(
                $"Could not reach Ollama at {_opt.BaseUrl}. Is it running? ({ex.Message})", inner: ex);
        }
        catch (JsonException ex)
        {
            throw new LlmUnavailableException("Ollama returned a reply that could not be read.", inner: ex);
        }
    }

    // ---- Ollama wire format ----

    private sealed class ChatRequest
    {
        [JsonPropertyName("model")] public string Model { get; set; } = "";
        [JsonPropertyName("messages")] public List<ChatMessage> Messages { get; set; } = new();
        [JsonPropertyName("stream")] public bool Stream { get; set; }
        [JsonPropertyName("format")] public string Format { get; set; } = "json";
        [JsonPropertyName("options")] public ChatOptions Options { get; set; } = new();
    }

    private sealed class ChatMessage
    {
        [JsonPropertyName("role")] public string Role { get; set; } = "";
        [JsonPropertyName("content")] public string Content { get; set; } = "";
    }

    private sealed class ChatOptions
    {
        [JsonPropertyName("temperature")] public double Temperature { get; set; }
        [JsonPropertyName("num_ctx")] public int NumCtx { get; set; }
    }

    private sealed class ChatResponse
    {
        [JsonPropertyName("model")] public string? Model { get; set; }
        [JsonPropertyName("message")] public ChatMessage? Message { get; set; }
    }
}