using CrmSync.Domain.Schema;

namespace CrmSync.Application.Abstractions;

/// <summary>Reads columns or fields into the common SchemaObject model.</summary>
public interface ISchemaReader
{
    Task<SchemaObject> ReadAsync(string name, CancellationToken ct = default);
}

/// <summary>Reads SQL Server tables, for example "dbo.Customer".</summary>
public interface ISourceSchemaReader : ISchemaReader { }

/// <summary>Reads Salesforce objects through the Describe API, for example "Account".</summary>
public interface ISalesforceSchemaReader : ISchemaReader { }