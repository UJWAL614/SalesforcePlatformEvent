using CrmSync.Application.Abstractions;
using CrmSync.Domain.Mapping;

namespace CrmSync.Application.Mapping;

/// <summary>
/// Steps (design document, section 5): guard the instruction, build the prompt, call the model,
/// parse the JSON (one automatic retry with the parse error), then run the validator.
/// Saving the draft, the PromptSession row and the version number belong to the caller.
/// </summary>
public sealed class MappingGenerator : IMappingGenerator
{
    private const int MaxAttempts = 2; // first try plus one retry

    private readonly IPromptGuard _guard;
    private readonly ILlmClient _llm;
    private readonly IMappingValidator _validator;
    private readonly ILlmCallLog _callLog;

    public MappingGenerator(IPromptGuard guard, ILlmClient llm, IMappingValidator validator, ILlmCallLog callLog)
    {
        _guard = guard;
        _llm = llm;
        _validator = validator;
        _callLog = callLog;
    }

    public async Task<MappingGenerationResult> GenerateAsync(MappingGenerationRequest request, CancellationToken ct = default)
    {
        var check = _guard.Check(request.Instruction);
        if (!check.IsAllowed)
            throw new PromptRejectedException(check.Reason ?? "Instruction was rejected.");

        var messages = MappingPromptBuilder.BuildMessages(request);
        string lastError = "";

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            LlmResponse response;
            try
            {
                response = await _llm.CompleteJsonAsync(messages, ct);
            }
            catch (LlmUnavailableException ex)
            {
                await LogAsync(request, "unknown", 0, ex.IsTimeout ? LlmOutcome.Timeout : LlmOutcome.Unavailable, ct);
                throw;
            }

            MappingDraft draft;
            try
            {
                draft = MappingJsonParser.Parse(response.Content);
            }
            catch (MappingParseException ex)
            {
                lastError = ex.Message;
                await LogAsync(request, response.Model, response.DurationMs, LlmOutcome.InvalidJson, ct);
                messages = MappingPromptBuilder.BuildRetryMessages(messages, response.Content, ex.Message);
                continue;
            }

            // Never trust the model for which table or object this mapping is for.
            draft = draft with { SourceTable = request.Source.Name, TargetObject = request.Target.Name };

            var validation = _validator.Validate(draft, request.Source, request.Target);

            await LogAsync(request, response.Model, response.DurationMs,
                validation.IsValid ? LlmOutcome.Ok : LlmOutcome.ValidationFailed, ct);

            return new MappingGenerationResult(draft, validation, response.Model, MappingPromptBuilder.PromptVersion, attempt);
        }

        throw new MappingGenerationException(
            $"The model did not return a valid mapping after {MaxAttempts} attempts. Last problem: {lastError}");
    }

    // A failure to write the log must never fail the user's request.
    private async Task LogAsync(MappingGenerationRequest request, string model, int durationMs, string outcome, CancellationToken ct)
    {
        try
        {
            await _callLog.RecordAsync(new LlmCallRecord(request.CorrelationId, _llm.Provider, model, durationMs, outcome), ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // logging is best effort
        }
    }
}