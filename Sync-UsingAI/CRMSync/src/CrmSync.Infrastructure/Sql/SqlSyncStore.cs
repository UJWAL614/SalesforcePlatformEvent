using System.Data;
using CrmSync.Application.Abstractions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace CrmSync.Infrastructure.Sql;

/// <summary>
/// sync.SyncRun, sync.SyncError, sync.SyncWatermark and sync.SalesforceIdMap. Every value is a parameter.
/// </summary>
public sealed class SqlSyncStore : ISyncStore
{
    private const int KeyChunk = 500;

    private const string RunColumns =
        "RunId, MappingId, Direction, Mode, FilterJson, StartedAt, EndedAt, Status, " +
        "RowsRead, RowsSucceeded, RowsFailed, RowsSkipped, TriggeredBy, RequestedBy";

    private readonly SourceDbOptions _db;

    public SqlSyncStore(IOptions<SourceDbOptions> db)
    {
        _db = db.Value;
    }

    // ---------- runs ----------

    public async Task<bool> TryCreateRunAsync(NewSyncRun run, CancellationToken ct = default)
    {
        // One statement checks for a running run and inserts, so two requests cannot both start.
        const string sql = @"
INSERT INTO sync.SyncRun (RunId, MappingId, Direction, Mode, FilterJson, Status, TriggeredBy, RequestedBy)
SELECT @runId, @mappingId, @direction, @mode, @filter, 'Running', @triggeredBy, @requestedBy
WHERE NOT EXISTS (
    SELECT 1 FROM sync.SyncRun WITH (UPDLOCK, HOLDLOCK)
    WHERE MappingId = @mappingId AND Direction = @direction AND Status = 'Running');";

        await using var connection = await OpenAsync(ct);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@runId", SqlDbType.UniqueIdentifier).Value = run.RunId;
        command.Parameters.Add("@mappingId", SqlDbType.UniqueIdentifier).Value = run.MappingId;
        command.Parameters.Add("@direction", SqlDbType.VarChar, 10).Value = run.Direction;
        command.Parameters.Add("@mode", SqlDbType.VarChar, 12).Value = run.Mode;
        command.Parameters.Add("@filter", SqlDbType.NVarChar, -1).Value = (object?)run.FilterJson ?? DBNull.Value;
        command.Parameters.Add("@triggeredBy", SqlDbType.VarChar, 20).Value = run.TriggeredBy;
        command.Parameters.Add("@requestedBy", SqlDbType.NVarChar, 256).Value = Limit(run.RequestedBy, 256);

        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task UpdateRunAsync(Guid runId, RunCounters counters, string? filterJson, CancellationToken ct = default)
    {
        const string sql = @"
UPDATE sync.SyncRun
SET RowsRead = @read, RowsSucceeded = @succeeded, RowsFailed = @failed, RowsSkipped = @skipped,
    FilterJson = COALESCE(@filter, FilterJson)
WHERE RunId = @runId;";

        await ExecuteCountersAsync(sql, runId, counters, filterJson, null, ct);
    }

    public async Task CompleteRunAsync(Guid runId, string status, RunCounters counters, string? filterJson, CancellationToken ct = default)
    {
        const string sql = @"
UPDATE sync.SyncRun
SET Status = @status, EndedAt = SYSUTCDATETIME(),
    RowsRead = @read, RowsSucceeded = @succeeded, RowsFailed = @failed, RowsSkipped = @skipped,
    FilterJson = COALESCE(@filter, FilterJson)
WHERE RunId = @runId;";

        await ExecuteCountersAsync(sql, runId, counters, filterJson, status, ct);
    }

    public async Task<int> AbandonRunningRunsAsync(CancellationToken ct = default)
    {
        const string sql = "UPDATE sync.SyncRun SET Status = 'Failed', EndedAt = SYSUTCDATETIME() WHERE Status = 'Running';";

        await using var connection = await OpenAsync(ct);
        await using var command = new SqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private async Task ExecuteCountersAsync(
        string sql, Guid runId, RunCounters counters, string? filterJson, string? status, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@runId", SqlDbType.UniqueIdentifier).Value = runId;
        command.Parameters.Add("@read", SqlDbType.Int).Value = counters.Read;
        command.Parameters.Add("@succeeded", SqlDbType.Int).Value = counters.Succeeded;
        command.Parameters.Add("@failed", SqlDbType.Int).Value = counters.Failed;
        command.Parameters.Add("@skipped", SqlDbType.Int).Value = counters.Skipped;
        command.Parameters.Add("@filter", SqlDbType.NVarChar, -1).Value = (object?)filterJson ?? DBNull.Value;
        if (status is not null)
            command.Parameters.Add("@status", SqlDbType.VarChar, 20).Value = status;

        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<SyncRunRecord?> GetRunAsync(Guid runId, CancellationToken ct = default)
    {
        var sql = $"SELECT {RunColumns} FROM sync.SyncRun WHERE RunId = @runId;";

        await using var connection = await OpenAsync(ct);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@runId", SqlDbType.UniqueIdentifier).Value = runId;

        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadRun(reader) : null;
    }

    public async Task<IReadOnlyList<SyncRunRecord>> ListRunsAsync(RunFilter filter, CancellationToken ct = default)
    {
        var sql = $@"
SELECT {RunColumns} FROM sync.SyncRun
WHERE (@direction IS NULL OR Direction = @direction)
  AND (@status IS NULL OR Status = @status)
ORDER BY StartedAt DESC, RunId
OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY;";

        await using var connection = await OpenAsync(ct);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@direction", SqlDbType.VarChar, 10).Value = (object?)filter.Direction ?? DBNull.Value;
        command.Parameters.Add("@status", SqlDbType.VarChar, 20).Value = (object?)filter.Status ?? DBNull.Value;
        command.Parameters.Add("@skip", SqlDbType.Int).Value = (Math.Max(filter.Page, 1) - 1) * filter.PageSize;
        command.Parameters.Add("@take", SqlDbType.Int).Value = filter.PageSize;

        var runs = new List<SyncRunRecord>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            runs.Add(ReadRun(reader));
        return runs;
    }

    private static SyncRunRecord ReadRun(SqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3),
        r.IsDBNull(4) ? null : r.GetString(4),
        r.GetDateTime(5), r.IsDBNull(6) ? null : r.GetDateTime(6), r.GetString(7),
        r.GetInt32(8), r.GetInt32(9), r.GetInt32(10), r.GetInt32(11),
        r.GetString(12), r.GetString(13));

    // ---------- errors ----------

    public async Task AddErrorsAsync(Guid runId, IReadOnlyCollection<NewSyncError> errors, CancellationToken ct = default)
    {
        if (errors.Count == 0) return;

        const string sql = @"
INSERT INTO sync.SyncError (RunId, SourceKey, ErrorCode, ErrorMessage, PayloadJson, NextRetryAt)
VALUES (@runId, @key, @code, @message, @payload, @nextRetry);";

        await using var connection = await OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct);
        await using var command = new SqlCommand(sql, connection, transaction);

        var runParam = command.Parameters.Add("@runId", SqlDbType.UniqueIdentifier);
        var keyParam = command.Parameters.Add("@key", SqlDbType.NVarChar, 128);
        var codeParam = command.Parameters.Add("@code", SqlDbType.VarChar, 60);
        var messageParam = command.Parameters.Add("@message", SqlDbType.NVarChar, 2000);
        var payloadParam = command.Parameters.Add("@payload", SqlDbType.NVarChar, -1);
        var retryParam = command.Parameters.Add("@nextRetry", SqlDbType.DateTime2);

        foreach (var e in errors)
        {
            runParam.Value = runId;
            keyParam.Value = Limit(e.SourceKey, 128);
            codeParam.Value = Limit(e.ErrorCode, 60);
            messageParam.Value = Limit(e.ErrorMessage, 2000);
            payloadParam.Value = (object?)e.PayloadJson ?? DBNull.Value;
            retryParam.Value = (object?)e.NextRetryAt ?? DBNull.Value;
            await command.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<SyncErrorRecord>> GetErrorsAsync(Guid runId, CancellationToken ct = default)
    {
        const string sql = @"
SELECT TOP (200) ErrorId, RunId, SourceKey, ErrorCode, ErrorMessage, PayloadJson, RetryCount, NextRetryAt, Status
FROM sync.SyncError WHERE RunId = @runId ORDER BY ErrorId;";

        await using var connection = await OpenAsync(ct);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@runId", SqlDbType.UniqueIdentifier).Value = runId;

        var errors = new List<SyncErrorRecord>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            errors.Add(new SyncErrorRecord(
                reader.GetInt64(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetDateTime(7), reader.GetString(8)));
        }
        return errors;
    }

    // ---------- watermark ----------

    public async Task<byte[]?> GetWatermarkAsync(Guid mappingId, string direction, CancellationToken ct = default)
    {
        const string sql = "SELECT LastRowVersion FROM sync.SyncWatermark WHERE MappingId = @mappingId AND Direction = @direction;";

        await using var connection = await OpenAsync(ct);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@mappingId", SqlDbType.UniqueIdentifier).Value = mappingId;
        command.Parameters.Add("@direction", SqlDbType.VarChar, 10).Value = direction;

        var value = await command.ExecuteScalarAsync(ct);
        return value as byte[];
    }

    public async Task SetWatermarkAsync(Guid mappingId, string direction, byte[] rowVersion, CancellationToken ct = default)
    {
        const string sql = @"
MERGE sync.SyncWatermark WITH (HOLDLOCK) AS t
USING (SELECT @mappingId AS MappingId, @direction AS Direction) AS s
   ON t.MappingId = s.MappingId AND t.Direction = s.Direction
WHEN MATCHED THEN UPDATE SET LastRowVersion = @rowVersion, UpdatedAt = SYSUTCDATETIME()
WHEN NOT MATCHED THEN INSERT (MappingId, Direction, LastRowVersion) VALUES (@mappingId, @direction, @rowVersion);";

        await using var connection = await OpenAsync(ct);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@mappingId", SqlDbType.UniqueIdentifier).Value = mappingId;
        command.Parameters.Add("@direction", SqlDbType.VarChar, 10).Value = direction;
        command.Parameters.Add("@rowVersion", SqlDbType.Binary, 8).Value = rowVersion;
        await command.ExecuteNonQueryAsync(ct);
    }

    // ---------- source key <-> Salesforce Id ----------

    public async Task<IReadOnlyDictionary<string, IdMapEntry>> GetIdMapAsync(
        string sourceTable, string salesforceObject, IReadOnlyCollection<string> sourceKeys, CancellationToken ct = default)
    {
        var result = new Dictionary<string, IdMapEntry>(StringComparer.OrdinalIgnoreCase);
        if (sourceKeys.Count == 0) return result;

        await using var connection = await OpenAsync(ct);

        foreach (var chunk in sourceKeys.Chunk(KeyChunk))
        {
            var names = chunk.Select((_, i) => "@k" + i).ToList();
            var sql = $@"
SELECT SourceKey, SalesforceId, RowHash FROM sync.SalesforceIdMap
WHERE SourceTable = @table AND SalesforceObject = @object AND SourceKey IN ({string.Join(", ", names)});";

            await using var command = new SqlCommand(sql, connection);
            command.Parameters.Add("@table", SqlDbType.NVarChar, 256).Value = sourceTable;
            command.Parameters.Add("@object", SqlDbType.NVarChar, 80).Value = salesforceObject;
            for (var i = 0; i < chunk.Length; i++)
                command.Parameters.Add(names[i], SqlDbType.NVarChar, 128).Value = chunk[i];

            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var key = reader.GetString(0);
                result[key] = new IdMapEntry(key, reader.GetString(1).Trim(), (byte[])reader.GetValue(2));
            }
        }

        return result;
    }

    public async Task SaveIdMapAsync(
        string sourceTable, string salesforceObject, IReadOnlyCollection<IdMapEntry> entries, CancellationToken ct = default)
    {
        if (entries.Count == 0) return;

        const string sql = @"
UPDATE sync.SalesforceIdMap
   SET SalesforceId = @id, RowHash = @hash, LastSyncedAt = SYSUTCDATETIME()
 WHERE SourceTable = @table AND SourceKey = @key AND SalesforceObject = @object;
IF @@ROWCOUNT = 0
    INSERT INTO sync.SalesforceIdMap (SourceTable, SourceKey, SalesforceObject, SalesforceId, RowHash, LastSyncedAt)
    VALUES (@table, @key, @object, @id, @hash, SYSUTCDATETIME());";

        await using var connection = await OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct);
        await using var command = new SqlCommand(sql, connection, transaction);

        command.Parameters.Add("@table", SqlDbType.NVarChar, 256).Value = sourceTable;
        command.Parameters.Add("@object", SqlDbType.NVarChar, 80).Value = salesforceObject;
        var key = command.Parameters.Add("@key", SqlDbType.NVarChar, 128);
        var id = command.Parameters.Add("@id", SqlDbType.Char, 18);
        var hash = command.Parameters.Add("@hash", SqlDbType.Binary, 32);

        foreach (var e in entries)
        {
            key.Value = Limit(e.SourceKey, 128);
            id.Value = e.SalesforceId;
            hash.Value = e.RowHash;
            await command.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
    }

    // ---------- helpers ----------

    private async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqlConnection(_db.ConnectionString);
        await connection.OpenAsync(ct);
        return connection;
    }

    private static string Limit(string value, int max) => value.Length <= max ? value : value[..max];
}
