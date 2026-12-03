using System.Data;
using CrmSync.Application.Abstractions;
using CrmSync.Domain.Schema;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace CrmSync.Infrastructure.Sql;

/// <summary>
/// Reads the columns of an allow-listed SQL Server table from sys.columns
/// and maps them into the common SchemaObject model.
/// </summary>
public sealed class SqlServerSchemaReader : ISourceSchemaReader
{
    // The table name is always passed as a parameter, never concatenated into the SQL.
    private const string ColumnsSql = @"
SELECT c.name,
       t.name        AS type_name,
       c.max_length,
       c.is_nullable,
       c.is_identity,
       c.is_computed,
       CASE WHEN pk.column_id IS NULL THEN 0 ELSE 1 END AS is_primary_key
FROM sys.columns c
JOIN sys.types t ON t.user_type_id = c.user_type_id
LEFT JOIN (
    SELECT ic.object_id, ic.column_id
    FROM sys.indexes i
    JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
    WHERE i.is_primary_key = 1
) pk ON pk.object_id = c.object_id AND pk.column_id = c.column_id
WHERE c.object_id = OBJECT_ID(@fullName)
ORDER BY c.column_id;";

    private readonly SourceDbOptions _db;
    private readonly SyncOptions _sync;

    public SqlServerSchemaReader(IOptions<SourceDbOptions> db, IOptions<SyncOptions> sync)
    {
        _db = db.Value;
        _sync = sync.Value;
    }

    public async Task<SchemaObject> ReadAsync(string tableName, CancellationToken ct = default)
    {
        var table = Normalize(tableName);

        if (!_sync.AllowedSourceTables.Contains(table, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Table '{table}' is not in Sync:AllowedSourceTables.");

        await using var connection = new SqlConnection(_db.ConnectionString);
        await connection.OpenAsync(ct);

        await using var command = new SqlCommand(ColumnsSql, connection);
        command.Parameters.Add("@fullName", SqlDbType.NVarChar, 300).Value = table;

        var fields = new List<SchemaField>();

        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var name = reader.GetString(0);
                var sqlType = reader.GetString(1);
                var maxLength = reader.GetInt16(2);
                var nullable = reader.GetBoolean(3);
                var identity = reader.GetBoolean(4);
                var computed = reader.GetBoolean(5);
                var primaryKey = reader.GetInt32(6) == 1;

                // sys.types reports rowversion columns as "timestamp"
                var dataType = sqlType == "timestamp" ? "rowversion" : sqlType;
                var system = identity || computed || dataType == "rowversion";

                fields.Add(new SchemaField(
                    Name: name,
                    Label: name,
                    DataType: dataType,
                    Length: LengthOf(dataType, maxLength),
                    Nullable: nullable,
                    Required: !nullable && !system,
                    Createable: !computed,
                    Updateable: !system,
                    PicklistValues: Array.Empty<string>(),
                    IsPrimaryKey: primaryKey));
            }
        }

        if (fields.Count == 0)
            throw new InvalidOperationException($"Table '{table}' was not found in the source database.");

        // A single-column primary key is the sync key; composite keys are not supported in the MVP.
        var keys = fields.Where(f => f.IsPrimaryKey).ToList();
        return new SchemaObject(table, fields, keys.Count == 1 ? keys[0].Name : null);
    }

    // "Customer" becomes "dbo.Customer"
    private static string Normalize(string tableName)
    {
        var t = tableName.Trim();
        return t.Contains('.') ? t : $"dbo.{t}";
    }

    // sys.columns.max_length is in bytes (-1 = max); nchar and nvarchar use 2 bytes per character.
    private static int? LengthOf(string dataType, short maxLength) => dataType switch
    {
        "nvarchar" or "nchar" => maxLength < 0 ? null : maxLength / 2,
        "varchar" or "char" or "varbinary" or "binary" => maxLength < 0 ? null : maxLength,
        _ => null
    };
}