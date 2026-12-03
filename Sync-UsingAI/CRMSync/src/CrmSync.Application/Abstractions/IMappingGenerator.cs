using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;
using CrmSync.Domain.Schema;

namespace CrmSync.Application.Abstractions;

/// <summary>
/// Everything the generator needs. The caller reads both schemas (ISchemaReader) and, for refine,
/// passes the current mapping. SampleRows must already be masked (see SampleMasker).
/// </summary>
public sealed record MappingGenerationRequest(
    SchemaObject Source,
    SchemaObject Target,
    string? Instruction,
    Guid CorrelationId,
    MappingDraft? CurrentMapping = null,
    IReadOnlyList<IReadOnlyDictionary<string, string?>>? SampleRows = null);

public sealed record MappingGenerationResult(
    MappingDraft Draft,
    ValidationResult Validation,
    string Model,
    string PromptVersion,
    int Attempts);

/// <summary>The instruction was refused by IPromptGuard. The API returns 400 with Reason.</summary>
public sealed class PromptRejectedException : Exception
{
    public string Reason { get; }

    public PromptRejectedException(string reason) : base(reason)
    {
        Reason = reason;
    }
}

/// <summary>The model did not return a usable mapping after the automatic retry. The API returns 422.</summary>
public sealed class MappingGenerationException : Exception
{
    public MappingGenerationException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Generate (no CurrentMapping) or refine (with CurrentMapping) a draft mapping with the LLM.</summary>
public interface IMappingGenerator
{
    Task<MappingGenerationResult> GenerateAsync(MappingGenerationRequest request, CancellationToken ct = default);
}