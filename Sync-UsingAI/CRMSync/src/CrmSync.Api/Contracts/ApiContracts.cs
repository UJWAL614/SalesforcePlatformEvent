using System.Text.Json;
using CrmSync.Application.Abstractions;
using CrmSync.Application.Mapping;
using CrmSync.Application.Sync;
using CrmSync.Domain.Mapping;

namespace CrmSync.Api.Contracts;

// ---------- requests ----------

/// <summary>TargetObject is "Account" or "Contact". Instruction is optional free text from the user.</summary>
public sealed record GenerateMappingRequest(string SourceTable, string TargetObject, string? Instruction);

public sealed record RefineMappingRequest(string Instruction);

/// <summary>Action is Accept, Edit or Reject. For Edit, a missing TargetField or Transform keeps the current value.</summary>
public sealed record RuleEditRequest(RuleAction Action, string? TargetField, TransformSpec? Transform);

// ---------- responses ----------

public sealed record ValidationResponse(
    bool IsValid,
    int ErrorCount,
    int WarningCount,
    IReadOnlyList<ValidationIssue> Issues);

public sealed record MappingResponse(
    MappingHeader Header,
    IReadOnlyList<StoredRule> Rules,
    IReadOnlyList<string> UnmappedColumns,
    ValidationResponse Validation,
    IReadOnlyList<long> ChangedRuleIds)
{
    public static MappingResponse From(MappingResult result) => new(
        result.Mapping.Header,
        result.Mapping.Rules,
        result.Mapping.UnmappedColumns,
        new ValidationResponse(
            result.Validation.IsValid,
            result.Validation.ErrorCount,
            result.Validation.WarningCount,
            result.Validation.Issues),
        result.ChangedRuleIds);
}

public sealed record SourcesResponse(
    IReadOnlyList<string> SourceTables,
    IReadOnlyList<string> TargetObjects);

// ---------- push ----------

/// <summary>The only filters allowed. ChangedSince is a rowversion such as 0x00000000000007D1.</summary>
public sealed record PushFilterRequest(bool? IsActive, string? KeyFrom, string? KeyTo, string? ChangedSince);

public sealed record PushPreviewRequest(Guid MappingId, PushFilterRequest? Filter, int? Limit);

public sealed record PushPreviewResponse(
    Guid MappingId,
    int Version,
    MappingStatus Status,
    int RecordsWithErrors,
    IReadOnlyList<PreviewRecord> Records,
    IReadOnlyList<ValidationIssue> MappingIssues)
{
    public static PushPreviewResponse From(PushPreview preview) => new(
        preview.MappingId,
        preview.Version,
        preview.Status,
        preview.Records.Count(r => r.Issues.Any(i => i.Severity == IssueSeverity.Error)),
        preview.Records,
        preview.MappingIssues);
}

// ---------- push runs ----------

/// <summary>Mode is DryRun, Incremental or Full. A missing mode means DryRun, the safe one.</summary>
public sealed record PushRunRequest(Guid MappingId, PushMode Mode, PushFilterRequest? Filter);

public sealed record PushRunStarted(Guid RunId, string Status);

public sealed record SyncRunResponse(
    Guid RunId, Guid MappingId, string Direction, string Mode, string Status,
    DateTime StartedAt, DateTime? EndedAt,
    int RowsRead, int RowsSucceeded, int RowsFailed, int RowsSkipped,
    string TriggeredBy, string RequestedBy,
    JsonElement? Filter, JsonElement? DryRun)
{
    /// <summary>For a dry run, DryRun holds { wouldCreate, wouldUpdate }; RowsSucceeded then means "would succeed".</summary>
    public static SyncRunResponse From(SyncRunRecord r)
    {
        JsonElement? filter = null, dryRun = null;

        if (r.FilterJson is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(r.FilterJson);
                if (doc.RootElement.TryGetProperty("filter", out var f)) filter = f.Clone();
                if (doc.RootElement.TryGetProperty("dryRun", out var d) && d.ValueKind == JsonValueKind.Object) dryRun = d.Clone();
            }
            catch (JsonException)
            {
                // an unreadable filter is not worth failing the whole response
            }
        }

        return new SyncRunResponse(
            r.RunId, r.MappingId, r.Direction, r.Mode, r.Status, r.StartedAt, r.EndedAt,
            r.RowsRead, r.RowsSucceeded, r.RowsFailed, r.RowsSkipped, r.TriggeredBy, r.RequestedBy, filter, dryRun);
    }
}

public sealed record RunDetailsResponse(SyncRunResponse Run, IReadOnlyList<SyncErrorRecord> Errors)
{
    public static RunDetailsResponse From(RunDetails d) => new(SyncRunResponse.From(d.Run), d.Errors);
}
