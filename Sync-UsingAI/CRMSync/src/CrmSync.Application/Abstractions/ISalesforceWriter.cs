namespace CrmSync.Application.Abstractions;

/// <summary>
/// The Salesforce side of a push failed as a whole (not one record). Code is a stable text such as
/// REQUEST_LIMIT_EXCEEDED, AUTH_FAILED, UNAVAILABLE or APEX_NOT_DEPLOYED; it is stored in SyncError.
/// </summary>
public sealed class SalesforceCallException : Exception
{
    public string Code { get; }

    public SalesforceCallException(string code, string message, Exception? inner = null) : base(message, inner)
    {
        Code = code;
    }
}

/// <summary>The result for one record of an upsert batch. Results come back in the order the records were sent.</summary>
public sealed record UpsertOutcome(
    bool Success,
    string? SalesforceId,
    bool Created,
    string? ErrorCode,
    string? ErrorMessage);

/// <summary>Upserts records on an External ID with the Composite API (up to 200 per call, allOrNone=false).</summary>
public interface ISalesforceWriter
{
    Task<IReadOnlyList<UpsertOutcome>> UpsertAsync(
        string salesforceObject,
        string externalIdField,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> records,
        CancellationToken ct = default);
}

/// <summary>The Apex validation endpoint's verdict for one record (design document, section 9).</summary>
public sealed record RecordCheck(string SourceId, bool Valid, IReadOnlyList<string> Errors);

/// <summary>Calls /services/apexrest/crmsync/v1/{accounts|contacts}/validate before anything is written.</summary>
public interface ISalesforceRecordValidator
{
    Task<IReadOnlyList<RecordCheck>> ValidateAsync(
        string salesforceObject,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> records,
        CancellationToken ct = default);
}
