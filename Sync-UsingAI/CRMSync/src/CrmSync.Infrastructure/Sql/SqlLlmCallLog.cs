using System.Data;
using CrmSync.Application.Abstractions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace CrmSync.Infrastructure.Sql;

/// <summary>Inserts one row per model call into sync.LlmCallLog (no prompts, no replies).</summary>
public sealed class SqlLlmCallLog : ILlmCallLog
{
    private const string InsertSql = @"
INSERT INTO sync.LlmCallLog (CorrelationId, Provider, Model, DurationMs, Outcome)
VALUES (@correlationId, @provider, @model, @durationMs, @outcome);";

    private readonly SourceDbOptions _db;

    public SqlLlmCallLog(IOptions<SourceDbOptions> db)
    {
        _db = db.Value;
    }

    public async Task RecordAsync(LlmCallRecord record, CancellationToken ct = default)
    {
        await using var connection = new SqlConnection(_db.ConnectionString);
        await connection.OpenAsync(ct);

        await using var command = new SqlCommand(InsertSql, connection);
        command.Parameters.Add("@correlationId", SqlDbType.UniqueIdentifier).Value = record.CorrelationId;
        command.Parameters.Add("@provider", SqlDbType.VarChar, 30).Value = Truncate(record.Provider, 30);
        command.Parameters.Add("@model", SqlDbType.NVarChar, 80).Value = Truncate(record.Model, 80);
        command.Parameters.Add("@durationMs", SqlDbType.Int).Value = record.DurationMs;
        command.Parameters.Add("@outcome", SqlDbType.VarChar, 30).Value = Truncate(record.Outcome, 30);

        await command.ExecuteNonQueryAsync(ct);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}