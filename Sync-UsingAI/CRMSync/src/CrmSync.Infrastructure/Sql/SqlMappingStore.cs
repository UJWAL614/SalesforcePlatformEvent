using System.Data;
using CrmSync.Application.Abstractions;
using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace CrmSync.Infrastructure.Sql;

/// <summary>
/// SQL Server implementation of IMappingStore (ADO.NET, parameterised statements only).
/// Every change runs in one transaction. Table and column names come from the create script in section 7.
/// </summary>
public sealed class SqlMappingStore : IMappingStore
{
    private const string HeaderColumns =
        "MappingId, SourceTable, TargetObject, ExternalIdField, Version, Status, GeneratedBy, LlmModel, ApprovedBy, ApprovedAt, CreatedAt";

    private const int UniqueViolation = 2601;
    private const int UniqueConstraintViolation = 2627;

    private readonly SourceDbOptions _db;

    public SqlMappingStore(IOptions<SourceDbOptions> db)
    {
        _db = db.Value;
    }

    // ---------- create ----------

    public async Task<StoredMapping> CreateVersionAsync(NewMappingVersion version, CancellationToken ct = default)
    {
        var draft = version.Draft;
        var id = Guid.NewGuid();

        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);

        try
        {
            // The range lock keeps two concurrent generates from taking the same version number.
            int next;
            await using (var cmd = Cmd(conn, tx, @"
SELECT ISNULL(MAX(Version), 0) + 1
FROM sync.FieldMapping WITH (UPDLOCK, HOLDLOCK)
WHERE SourceTable = @table AND TargetObject = @object;"))
            {
                Text(cmd, "@table", 256, draft.SourceTable);
                Text(cmd, "@object", 80, draft.TargetObject);
                next = (int)(await cmd.ExecuteScalarAsync(ct))!;
            }

            await using (var cmd = Cmd(conn, tx, @"
INSERT INTO sync.FieldMapping (MappingId, SourceTable, TargetObject, ExternalIdField, Version, Status, GeneratedBy, LlmModel)
VALUES (@id, @table, @object, @external, @version, 'Draft', @generatedBy, @model);"))
            {
                cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
                Text(cmd, "@table", 256, draft.SourceTable);
                Text(cmd, "@object", 80, draft.TargetObject);
                Text(cmd, "@external", 80, draft.ExternalIdField);
                cmd.Parameters.Add("@version", SqlDbType.Int).Value = next;
                cmd.Parameters.Add("@generatedBy", SqlDbType.VarChar, 20).Value = version.GeneratedBy;
                Text(cmd, "@model", 80, version.LlmModel);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            // Mapped rules first, then one row per unmapped column (TargetField NULL).
            foreach (var rule in draft.Rules.Where(r => r.TargetField is not null))
                await InsertRuleAsync(conn, tx, id, rule, version.ChangedColumns, ct);

            var unmapped = draft.UnmappedColumns
                .Concat(draft.Rules.Where(r => r.TargetField is null).Select(r => r.SourceColumn))
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var column in unmapped)
            {
                await InsertRuleAsync(conn, tx, id,
                    new MappingRuleDraft(column, null, new TransformSpec(), 1m, "Not mapped"), null, ct);
            }

            if (version.PromptKind is not null)
            {
                await using var cmd = Cmd(conn, tx, @"
INSERT INTO sync.PromptSession (MappingId, Kind, Instruction, CreatedBy)
VALUES (@id, @kind, @instruction, @by);");
                cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
                cmd.Parameters.Add("@kind", SqlDbType.VarChar, 10).Value = version.PromptKind;
                Text(cmd, "@instruction", 1000, version.Instruction);
                Text(cmd, "@by", 256, version.CreatedBy);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }
        catch (SqlException ex) when (ex.Number is UniqueViolation or UniqueConstraintViolation)
        {
            throw new MappingConflictException("Another version was saved at the same time. Please try again.");
        }

        return (await GetAsync(id, ct))!;
    }

    private static async Task InsertRuleAsync(
        SqlConnection conn, SqlTransaction tx, Guid mappingId, MappingRuleDraft rule,
        IReadOnlySet<string>? changedColumns, CancellationToken ct)
    {
        await using var cmd = Cmd(conn, tx, @"
INSERT INTO sync.MappingRule
    (MappingId, SourceColumn, TargetField, TransformType, TransformConfig, Confidence, Reason, ReviewStatus, ChangedByRefine)
VALUES
    (@id, @column, @target, @type, @config, @confidence, @reason, 'Pending', @changed);");

        cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = mappingId;
        Text(cmd, "@column", 128, rule.SourceColumn);
        Text(cmd, "@target", 80, rule.TargetField);
        cmd.Parameters.Add("@type", SqlDbType.VarChar, 30).Value = rule.Transform.Type.ToString();
        Text(cmd, "@config", -1, TransformConfig.ToJson(rule.Transform));

        // decimal(3,2): keep a wild model value from overflowing; the validator still reports out-of-range values.
        var confidence = Math.Clamp(Math.Round(rule.Confidence, 2), -9.99m, 9.99m);
        var p = cmd.Parameters.Add("@confidence", SqlDbType.Decimal);
        p.Precision = 3;
        p.Scale = 2;
        p.Value = confidence;

        Text(cmd, "@reason", 500, rule.Reason);
        cmd.Parameters.Add("@changed", SqlDbType.Bit).Value =
            changedColumns is not null && changedColumns.Contains(rule.SourceColumn);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---------- read ----------

    public async Task<StoredMapping?> GetAsync(Guid mappingId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);

        MappingHeader? header;
        await using (var cmd = Cmd(conn, null, $"SELECT {HeaderColumns} FROM sync.FieldMapping WHERE MappingId = @id;"))
        {
            cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = mappingId;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            header = await reader.ReadAsync(ct) ? ReadHeader(reader) : null;
        }

        if (header is null) return null;

        var rules = new List<StoredRule>();
        var unmapped = new List<string>();

        await using (var cmd = Cmd(conn, null, @"
SELECT RuleId, SourceColumn, TargetField, TransformType, TransformConfig, Confidence, Reason, ReviewStatus, ChangedByRefine
FROM sync.MappingRule
WHERE MappingId = @id
ORDER BY RuleId;"))
        {
            cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = mappingId;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var column = reader.GetString(1);
                if (reader.IsDBNull(2))
                {
                    unmapped.Add(column);
                    continue;
                }

                var type = Enum.TryParse<TransformType>(reader.GetString(3), out var t) ? t : TransformType.None;
                var transform = TransformConfig.FromJson(type, reader.IsDBNull(4) ? null : reader.GetString(4));

                var rule = new MappingRuleDraft(
                    column,
                    reader.GetString(2),
                    transform,
                    reader.GetDecimal(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6));

                rules.Add(new StoredRule(reader.GetInt64(0), rule, reader.GetString(7), reader.GetBoolean(8)));
            }
        }

        return new StoredMapping(header, rules, unmapped);
    }

    public async Task<IReadOnlyList<MappingHeader>> ListAsync(MappingFilter filter, CancellationToken ct = default)
    {
        var page = Math.Max(1, filter.Page);
        var size = Math.Clamp(filter.PageSize, 1, 100); // the API allows at most 100 per page

        await using var conn = await OpenAsync(ct);
        await using var cmd = Cmd(conn, null, $@"
SELECT {HeaderColumns}
FROM sync.FieldMapping
WHERE (@source IS NULL OR SourceTable = @source)
  AND (@object IS NULL OR TargetObject = @object)
  AND (@status IS NULL OR Status = @status)
ORDER BY SourceTable, TargetObject, Version DESC
OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY;");

        Text(cmd, "@source", 256, filter.SourceTable);
        Text(cmd, "@object", 80, filter.TargetObject);
        Text(cmd, "@status", 20, filter.Status?.ToString());
        cmd.Parameters.Add("@skip", SqlDbType.Int).Value = (page - 1) * size;
        cmd.Parameters.Add("@take", SqlDbType.Int).Value = size;

        var list = new List<MappingHeader>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadHeader(reader));
        return list;
    }

    public async Task<IReadOnlyList<PromptHistoryItem>> GetPromptsAsync(Guid mappingId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = Cmd(conn, null, @"
SELECT p.MappingId, m.Version, p.Kind, p.Instruction, p.CreatedBy, p.CreatedAt, m.LlmModel
FROM sync.FieldMapping me
JOIN sync.FieldMapping m ON m.SourceTable = me.SourceTable AND m.TargetObject = me.TargetObject
JOIN sync.PromptSession p ON p.MappingId = m.MappingId
WHERE me.MappingId = @id
ORDER BY p.CreatedAt, m.Version;");
        cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = mappingId;

        var list = new List<PromptHistoryItem>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new PromptHistoryItem(
                reader.GetGuid(0), reader.GetInt32(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4), reader.GetDateTime(5),
                reader.IsDBNull(6) ? null : reader.GetString(6)));
        }
        return list;
    }

    // ---------- change ----------

    public async Task<StoredMapping> UpdateRuleAsync(Guid mappingId, long ruleId, RuleEdit edit, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);

        string status;
        await using (var cmd = Cmd(conn, tx, "SELECT Status FROM sync.FieldMapping WITH (UPDLOCK) WHERE MappingId = @id;"))
        {
            cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = mappingId;
            status = (string?)await cmd.ExecuteScalarAsync(ct)
                     ?? throw new MappingNotFoundException($"Mapping {mappingId} was not found.");
        }

        if (status is not ("Draft" or "Validated"))
            throw new MappingConflictException($"A {status} mapping cannot be changed. Refine it to create a new version.");

        string? oldTarget, oldType, oldConfig;
        await using (var cmd = Cmd(conn, tx,
            "SELECT TargetField, TransformType, TransformConfig FROM sync.MappingRule WHERE RuleId = @rule AND MappingId = @id;"))
        {
            cmd.Parameters.Add("@rule", SqlDbType.BigInt).Value = ruleId;
            cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = mappingId;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                throw new MappingNotFoundException($"Rule {ruleId} was not found in mapping {mappingId}.");

            oldTarget = reader.IsDBNull(0) ? null : reader.GetString(0);
            oldType = reader.GetString(1);
            oldConfig = reader.IsDBNull(2) ? null : reader.GetString(2);
        }

        if (oldTarget is null)
            throw new MappingConflictException("This column is not mapped. Generate or refine the mapping to map it.");

        string reviewStatus;
        string newTarget = oldTarget, newType = oldType;
        string? newConfig = oldConfig;

        switch (edit.Action)
        {
            case RuleAction.Accept:
                reviewStatus = ReviewStatus.Accepted;
                break;

            case RuleAction.Reject:
                reviewStatus = ReviewStatus.Rejected;
                break;

            default: // Edit
                reviewStatus = ReviewStatus.Edited;
                if (edit.TargetField is not null) newTarget = edit.TargetField;
                if (edit.Transform is not null)
                {
                    newType = edit.Transform.Type.ToString();
                    newConfig = TransformConfig.ToJson(edit.Transform);
                }
                break;
        }

        await using (var cmd = Cmd(conn, tx, @"
UPDATE sync.MappingRule
SET ReviewStatus = @review, TargetField = @target, TransformType = @type, TransformConfig = @config
WHERE RuleId = @rule AND MappingId = @id;"))
        {
            cmd.Parameters.Add("@rule", SqlDbType.BigInt).Value = ruleId;
            cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = mappingId;
            cmd.Parameters.Add("@review", SqlDbType.VarChar, 20).Value = reviewStatus;
            Text(cmd, "@target", 80, newTarget);
            cmd.Parameters.Add("@type", SqlDbType.VarChar, 30).Value = newType;
            Text(cmd, "@config", -1, newConfig);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // Accepting changes nothing, so a Validated mapping stays Validated; an edit or reject needs a new check.
        if (status == "Validated" && edit.Action != RuleAction.Accept)
        {
            await using var cmd = Cmd(conn, tx,
                "UPDATE sync.FieldMapping SET Status = 'Draft' WHERE MappingId = @id AND Status = 'Validated';");
            cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = mappingId;
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return (await GetAsync(mappingId, ct))!;
    }

    public async Task<bool> TrySetStatusAsync(Guid mappingId, MappingStatus from, MappingStatus to, CancellationToken ct = default)
    {
        if (to is MappingStatus.Approved or MappingStatus.Retired || from is MappingStatus.Approved or MappingStatus.Retired)
            throw new ArgumentException("Only Draft and Validated can be set here. Use ApproveAsync to approve.");

        await using var conn = await OpenAsync(ct);
        await using var cmd = Cmd(conn, null,
            "UPDATE sync.FieldMapping SET Status = @to WHERE MappingId = @id AND Status = @from;");
        cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = mappingId;
        cmd.Parameters.Add("@from", SqlDbType.VarChar, 20).Value = from.ToString();
        cmd.Parameters.Add("@to", SqlDbType.VarChar, 20).Value = to.ToString();
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<StoredMapping> ApproveAsync(Guid mappingId, string approvedBy, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);

        try
        {
            string table, obj, status;
            int version;
            await using (var cmd = Cmd(conn, tx, @"
SELECT SourceTable, TargetObject, Version, Status
FROM sync.FieldMapping WITH (UPDLOCK, HOLDLOCK)
WHERE MappingId = @id;"))
            {
                cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = mappingId;
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                    throw new MappingNotFoundException($"Mapping {mappingId} was not found.");

                table = reader.GetString(0);
                obj = reader.GetString(1);
                version = reader.GetInt32(2);
                status = reader.GetString(3);
            }

            if (status != "Validated")
                throw new MappingConflictException($"Only a Validated mapping can be approved (this one is {status}).");

            await using (var cmd = Cmd(conn, tx, @"
SELECT COUNT(*) FROM sync.FieldMapping
WHERE SourceTable = @table AND TargetObject = @object AND Status = 'Approved' AND Version > @version;"))
            {
                Text(cmd, "@table", 256, table);
                Text(cmd, "@object", 80, obj);
                cmd.Parameters.Add("@version", SqlDbType.Int).Value = version;
                if ((int)(await cmd.ExecuteScalarAsync(ct))! > 0)
                    throw new MappingConflictException("A newer version of this mapping was approved first.");
            }

            // Retire first, so the filtered unique index (one Approved per table and object) is never violated.
            await using (var cmd = Cmd(conn, tx, @"
UPDATE sync.FieldMapping SET Status = 'Retired'
WHERE SourceTable = @table AND TargetObject = @object AND Status = 'Approved';"))
            {
                Text(cmd, "@table", 256, table);
                Text(cmd, "@object", 80, obj);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await using (var cmd = Cmd(conn, tx, @"
UPDATE sync.FieldMapping
SET Status = 'Approved', ApprovedBy = @by, ApprovedAt = SYSUTCDATETIME()
WHERE MappingId = @id;"))
            {
                cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = mappingId;
                Text(cmd, "@by", 256, approvedBy);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }
        catch (SqlException ex) when (ex.Number is UniqueViolation or UniqueConstraintViolation)
        {
            throw new MappingConflictException("Another version was approved first.");
        }

        return (await GetAsync(mappingId, ct))!;
    }

    // ---------- helpers ----------

    private async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        var conn = new SqlConnection(_db.ConnectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    private static SqlCommand Cmd(SqlConnection conn, SqlTransaction? tx, string sql) => new(sql, conn, tx);

    /// <summary>Adds a nvarchar parameter; a null value is sent as NULL. Size -1 means nvarchar(max). Longer text is cut to the column size.</summary>
    private static void Text(SqlCommand cmd, string name, int size, string? value)
    {
        var p = cmd.Parameters.Add(name, SqlDbType.NVarChar, size);
        if (value is null)
            p.Value = DBNull.Value;
        else
            p.Value = size > 0 && value.Length > size ? value[..size] : value;
    }

    private static MappingHeader ReadHeader(SqlDataReader r) => new(
        MappingId: r.GetGuid(0),
        SourceTable: r.GetString(1),
        TargetObject: r.GetString(2),
        ExternalIdField: r.GetString(3),
        Version: r.GetInt32(4),
        Status: Enum.Parse<MappingStatus>(r.GetString(5)),
        GeneratedBy: r.GetString(6),
        LlmModel: r.IsDBNull(7) ? null : r.GetString(7),
        ApprovedBy: r.IsDBNull(8) ? null : r.GetString(8),
        ApprovedAt: r.IsDBNull(9) ? null : r.GetDateTime(9),
        CreatedAt: r.GetDateTime(10));
}