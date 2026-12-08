using System.Data;
using System.Globalization;
using CrmSync.Application.Abstractions;
using CrmSync.Application.Sync;
using CrmSync.Domain.Schema;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace CrmSync.Infrastructure.Sql;

/// <summary>
/// Reads rows from a source table. Table and column names never come from the caller as text:
/// they are checked against the schema that SqlServerSchemaReader read from sys.columns (which also
/// enforces the allow-list), then quoted. Every value, including filter values, is a parameter.
/// </summary>
public sealed class SqlSourceRowReader : ISourceRowReader
{
    private readonly SourceDbOptions _db;

    public SqlSourceRowReader(IOptions<SourceDbOptions> db)
    {
        _db = db.Value;
    }

    public async Task<IReadOnlyList<SourceRow>> ReadAsync(SourceRowQuery query, CancellationToken ct = default)
    {
        var source = query.Source;
        var key = source.KeyField ?? throw new ArgumentException($"'{source.Name}' has no single-column primary key.");
        var fields = source.Fields.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var rowVersionColumn = source.Fields.FirstOrDefault(f => f.DataType == "rowversion")?.Name;

        // Column list: requested columns, then the key, then the rowversion; each only once.
        var names = new List<string>();
        foreach (var column in query.Columns.Append(key).Concat(rowVersionColumn is null ? Array.Empty<string>() : new[] { rowVersionColumn }))
        {
            if (!fields.TryGetValue(column, out var field))
                throw new ArgumentException($"Column '{column}' does not exist in '{source.Name}'.");
            if (!names.Contains(field.Name, StringComparer.OrdinalIgnoreCase))
                names.Add(field.Name);
        }

        var keyField = fields[key];
        var where = new List<string>();
        await using var command = new SqlCommand();

        var filter = query.Filter;

        if (filter.IsActive is bool active)
        {
            if (!fields.TryGetValue("IsActive", out var isActive))
                throw new ArgumentException($"The IsActive filter needs an IsActive column, and '{source.Name}' has none.");
            where.Add($"{Quote(isActive.Name)} = @isActive");
            command.Parameters.Add("@isActive", SqlDbType.Bit).Value = active;
        }

        if (!string.IsNullOrWhiteSpace(filter.KeyFrom))
        {
            where.Add($"{Quote(key)} >= @keyFrom");
            command.Parameters.Add(KeyParameter("@keyFrom", keyField, filter.KeyFrom));
        }

        if (!string.IsNullOrWhiteSpace(filter.KeyTo))
        {
            where.Add($"{Quote(key)} <= @keyTo");
            command.Parameters.Add(KeyParameter("@keyTo", keyField, filter.KeyTo));
        }

        if (filter.ChangedSinceRowVersion is { } since)
        {
            if (rowVersionColumn is null)
                throw new ArgumentException($"The changedSince filter needs a rowversion column, and '{source.Name}' has none.");
            where.Add($"{Quote(rowVersionColumn)} > @since");
            command.Parameters.Add("@since", SqlDbType.Binary, 8).Value = since;
        }

        var order = Quote(rowVersionColumn ?? key) + (rowVersionColumn is null ? "" : ", " + Quote(key));

        command.CommandText =
            $"SELECT TOP (@limit) {string.Join(", ", names.Select(Quote))} " +
            $"FROM {QuoteTable(source.Name)} " +
            (where.Count > 0 ? "WHERE " + string.Join(" AND ", where) + " " : "") +
            $"ORDER BY {order};";
        command.Parameters.Add("@limit", SqlDbType.Int).Value = Math.Max(query.Limit, 1);

        await using var connection = new SqlConnection(_db.ConnectionString);
        command.Connection = connection;
        await connection.OpenAsync(ct);

        var rows = new List<SourceRow>();
        await using var reader = await command.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            byte[]? rowVersion = null;
            string keyText = "";

            for (var i = 0; i < names.Count; i++)
            {
                var value = reader.IsDBNull(i) ? null : reader.GetValue(i);

                if (names[i].Equals(rowVersionColumn, StringComparison.OrdinalIgnoreCase))
                {
                    rowVersion = value as byte[];
                    continue; // not mapped data
                }

                values[names[i]] = value;
                if (names[i].Equals(key, StringComparison.OrdinalIgnoreCase))
                    keyText = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            }

            rows.Add(new SourceRow(keyText, values, rowVersion));
        }

        return rows;
    }

    // The key filter arrives as text; turn it into the key column's own type so a bad value is a 400, not a SQL error.
    private static SqlParameter KeyParameter(string name, SchemaField key, string text)
    {
        var p = new SqlParameter { ParameterName = name };
        var trimmed = text.Trim();

        switch (key.DataType)
        {
            case "int" or "smallint" or "tinyint" or "bigint":
                if (!long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                    throw new ArgumentException($"The key range value '{text}' is not a number, but '{key.Name}' is {key.DataType}.");
                p.SqlDbType = SqlDbType.BigInt;
                p.Value = number;
                break;

            case "uniqueidentifier":
                if (!Guid.TryParse(trimmed, out var guid))
                    throw new ArgumentException($"The key range value '{text}' is not a GUID.");
                p.SqlDbType = SqlDbType.UniqueIdentifier;
                p.Value = guid;
                break;

            default:
                p.SqlDbType = SqlDbType.NVarChar;
                p.Size = 450;
                p.Value = text;
                break;
        }

        return p;
    }

    private static string Quote(string identifier) => "[" + identifier.Replace("]", "]]") + "]";

    // "dbo.Customer" becomes [dbo].[Customer]
    private static string QuoteTable(string fullName)
    {
        var dot = fullName.IndexOf('.');
        return dot < 0 ? Quote(fullName) : Quote(fullName[..dot]) + "." + Quote(fullName[(dot + 1)..]);
    }
}
