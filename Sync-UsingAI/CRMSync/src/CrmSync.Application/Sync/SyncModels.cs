using System.Globalization;
using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;

namespace CrmSync.Application.Sync;

/// <summary>One source row. Key is the primary key as text (it becomes SourceId__c). RowVersion is null if the table has none.</summary>
public sealed record SourceRow(
    string Key,
    IReadOnlyDictionary<string, object?> Values,
    byte[]? RowVersion);

/// <summary>
/// The only filters a push accepts (design document, section 10). They are never raw SQL:
/// the reader turns each one into a parameterised condition.
/// </summary>
public sealed record PushFilter(
    bool? IsActive = null,
    string? KeyFrom = null,
    string? KeyTo = null,
    byte[]? ChangedSinceRowVersion = null)
{
    public static readonly PushFilter None = new();

    /// <summary>Parses "0x00000000000007D1" (or the same without 0x) into 8 bytes. Throws ArgumentException if it is not valid.</summary>
    public static byte[]? ParseRowVersion(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;

        var text = hex.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];

        if (text.Length != 16 || !text.All(Uri.IsHexDigit))
            throw new ArgumentException("changedSince must be a rowversion of 16 hex digits, for example 0x00000000000007D1.");

        return Convert.FromHexString(text);
    }

    public static string ToHex(byte[] rowVersion) => "0x" + Convert.ToHexString(rowVersion);
}

/// <summary>The payload for one row, exactly as it would be sent to Salesforce, and anything wrong with it.</summary>
public sealed record PayloadResult(
    string SourceKey,
    IReadOnlyDictionary<string, object?> Payload,
    IReadOnlyList<ValidationIssue> Issues)
{
    /// <summary>A row with an error is never sent. It goes to SyncError instead.</summary>
    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);
}

public sealed record PushPreviewCommand(
    Guid MappingId,
    PushFilter Filter,
    int Limit,
    string RequestedBy,
    Guid CorrelationId);

public sealed record PreviewRecord(
    string SourceKey,
    IReadOnlyDictionary<string, object?> Payload,
    IReadOnlyList<ValidationIssue> Issues);

public sealed record PushPreview(
    Guid MappingId,
    int Version,
    MappingStatus Status,
    IReadOnlyList<PreviewRecord> Records,
    IReadOnlyList<ValidationIssue> MappingIssues);
