namespace CrmSync.Domain.Schema;

/// <summary>
/// One column (SQL Server) or one field (Salesforce) in the common shape.
/// The LLM prompt, the validator and the UI mapping grid all work on this type.
/// </summary>
public sealed record SchemaField(
    string Name,
    string Label,
    string DataType,
    int? Length,
    bool Nullable,
    bool Required,
    bool Createable,
    bool Updateable,
    IReadOnlyList<string> PicklistValues,
    bool IsExternalId = false,
    bool IsPrimaryKey = false,
    bool RestrictedPicklist = false);

/// <summary>A table or Salesforce object: its name, its fields, and its key or External ID field.</summary>
public sealed record SchemaObject(
    string Name,
    IReadOnlyList<SchemaField> Fields,
    string? KeyField);