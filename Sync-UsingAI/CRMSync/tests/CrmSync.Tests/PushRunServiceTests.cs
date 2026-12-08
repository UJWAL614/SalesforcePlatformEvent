using System.Buffers.Binary;
using CrmSync.Application.Abstractions;
using CrmSync.Application.Mapping;
using CrmSync.Application.Sync;
using CrmSync.Domain.Mapping;
using CrmSync.Domain.Schema;
using Xunit;

namespace CrmSync.Tests;

// The push logic with fakes for SQL Server and Salesforce: no network, no database.
public class PushRunServiceTests
{
    private static readonly Guid MappingId = Guid.NewGuid();

    // ---------- schemas and mapping ----------

    private static readonly SchemaObject Source = new("dbo.Customer", new[]
    {
        new SchemaField("CustomerId", "CustomerId", "int", null, false, false, true, false, Array.Empty<string>(), IsPrimaryKey: true),
        new SchemaField("CompanyName", "CompanyName", "nvarchar", 120, false, true, true, true, Array.Empty<string>()),
        new SchemaField("Status", "Status", "char", 1, true, false, true, true, Array.Empty<string>()),
        new SchemaField("RowVer", "RowVer", "rowversion", null, false, false, true, false, Array.Empty<string>())
    }, "CustomerId");

    private static readonly SchemaObject Target = new("Account", new[]
    {
        new SchemaField("Name", "Name", "string", 255, false, true, true, true, Array.Empty<string>()),
        new SchemaField("Type", "Type", "picklist", null, true, false, true, true, new[] { "Customer", "Prospect" }),
        new SchemaField("SourceId__c", "Source Id", "string", 80, true, false, true, true, Array.Empty<string>(), IsExternalId: true)
    }, "SourceId__c");

    private static StoredMapping Mapping(MappingStatus status) => new(
        new MappingHeader(MappingId, "dbo.Customer", "Account", "SourceId__c", 1, status, "LLM", "test", null, null, DateTime.UtcNow),
        new[]
        {
            Rule(1, "CustomerId", "SourceId__c", new TransformSpec()),
            Rule(2, "CompanyName", "Name", new TransformSpec(TransformType.Trim)),
            Rule(3, "Status", "Type", new TransformSpec(TransformType.PicklistMap,
                new Dictionary<string, string> { ["A"] = "Customer", ["P"] = "Prospect" }))
        },
        Array.Empty<string>());

    private static StoredRule Rule(long id, string column, string target, TransformSpec transform) =>
        new(id, new MappingRuleDraft(column, target, transform, 0.95m, null), ReviewStatus.Accepted, false);

    private static byte[] Version(int n)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, n);
        return bytes;
    }

    private static SourceRow Row(int id, string name, string? status = "A") => new(
        id.ToString(),
        new Dictionary<string, object?> { ["CustomerId"] = id, ["CompanyName"] = name, ["Status"] = status },
        Version(id));

    // ---------- fixture ----------

    private sealed class Fixture
    {
        public FakeSyncStore Sync { get; } = new();
        public FakeRows Rows { get; } = new();
        public FakeWriter Writer { get; } = new();
        public FakeRecordValidator Apex { get; } = new();
        public FakeQueue Queue { get; } = new();
        public PushRunService Service { get; }

        public Fixture(MappingStatus status = MappingStatus.Approved, int batchSize = 200, StoredMapping? mapping = null, bool useApex = true, bool missingMapping = false)
        {
            Service = new PushRunService(
                new FakeMappingStore(missingMapping ? null : mapping ?? Mapping(status)), Sync, new FakeSource(), new FakeTarget(), Rows,
                new MappingValidator(), Writer, Apex, Queue,
                new PushRunOptions { BatchSize = batchSize, UseApexValidation = useApex });
        }

        public async Task<SyncRunRecord> RunAsync(PushMode mode)
        {
            var runId = await Service.StartAsync(new PushRunCommand(MappingId, mode, PushFilter.None, "tester", Guid.NewGuid()));
            await Service.ExecuteAsync(Queue.Jobs.Last());
            return (await Sync.GetRunAsync(runId))!;
        }

        public void AddRows(params SourceRow[] rows) => Rows.All.AddRange(rows);
    }

    // ---------- the tests ----------

    [Fact]
    public async Task Full_push_sends_every_row_and_records_ids_and_watermark()
    {
        var f = new Fixture();
        f.AddRows(Row(1, " Northwind Traders "), Row(2, "Contoso", "P"), Row(3, "Fabrikam"));

        var run = await f.RunAsync(PushMode.Full);

        Assert.Equal("Succeeded", run.Status);
        Assert.Equal((3, 3, 0, 0), (run.RowsRead, run.RowsSucceeded, run.RowsFailed, run.RowsSkipped));
        Assert.NotNull(run.EndedAt);

        var sent = Assert.Single(f.Writer.Calls);
        Assert.Equal(3, sent.Count);
        Assert.Equal("Northwind Traders", sent[0]["Name"]);   // trimmed
        Assert.Equal("Prospect", sent[1]["Type"]);            // picklist mapped
        Assert.Equal("1", sent[0]["SourceId__c"]);

        Assert.Equal(3, f.Sync.IdMap.Count);
        Assert.Equal(Version(3), f.Sync.Watermarks[(MappingId, "Push")]);
        Assert.Empty(f.Sync.Errors);
    }

    [Fact]
    public async Task Running_again_incrementally_reads_nothing()
    {
        var f = new Fixture();
        f.AddRows(Row(1, "A Ltd"), Row(2, "B Ltd"));
        await f.RunAsync(PushMode.Full);

        var second = await f.RunAsync(PushMode.Incremental);

        Assert.Equal(0, second.RowsRead);
        Assert.Single(f.Writer.Calls);   // nothing more was sent
    }

    [Fact]
    public async Task Running_a_full_push_again_skips_every_unchanged_row()
    {
        var f = new Fixture();
        f.AddRows(Row(1, "A Ltd"), Row(2, "B Ltd"), Row(3, "C Ltd"));
        await f.RunAsync(PushMode.Full);

        var second = await f.RunAsync(PushMode.Full);

        Assert.Equal((3, 0, 0, 3), (second.RowsRead, second.RowsSucceeded, second.RowsFailed, second.RowsSkipped));
        Assert.Single(f.Writer.Calls);   // the second run sent nothing
    }

    [Fact]
    public async Task Only_the_changed_row_is_sent_again()
    {
        var f = new Fixture();
        f.AddRows(Row(1, "A Ltd"), Row(2, "B Ltd"), Row(3, "C Ltd"));
        await f.RunAsync(PushMode.Full);

        ((Dictionary<string, object?>)f.Rows.All[1].Values)["CompanyName"] = "B Limited";
        var second = await f.RunAsync(PushMode.Full);

        Assert.Equal((3, 1, 0, 2), (second.RowsRead, second.RowsSucceeded, second.RowsFailed, second.RowsSkipped));
        Assert.Equal(2, f.Writer.Calls.Count);
        Assert.Equal("B Limited", Assert.Single(f.Writer.Calls[1])["Name"]);
    }

    [Fact]
    public async Task Dry_run_counts_but_writes_nothing()
    {
        var f = new Fixture(MappingStatus.Validated);
        f.AddRows(Row(1, "A Ltd"), Row(2, "B Ltd"), Row(3, "C Ltd"));

        var run = await f.RunAsync(PushMode.DryRun);

        Assert.Equal("Succeeded", run.Status);
        Assert.Equal(3, run.RowsRead);
        Assert.Equal(3, run.RowsSucceeded);   // "would succeed"
        Assert.Contains("\"wouldCreate\":3", run.FilterJson);
        Assert.Contains("\"wouldUpdate\":0", run.FilterJson);
        Assert.Empty(f.Writer.Calls);
        Assert.Empty(f.Sync.IdMap);
        Assert.Empty(f.Sync.Watermarks);
    }

    [Fact]
    public async Task A_row_with_bad_data_is_recorded_and_the_others_still_go()
    {
        var f = new Fixture();
        f.AddRows(Row(1, "A Ltd"), Row(2, "B Ltd", "X"), Row(3, "C Ltd"));   // "X" has no picklist mapping

        var run = await f.RunAsync(PushMode.Full);

        Assert.Equal("PartiallyFailed", run.Status);
        Assert.Equal((3, 2, 1, 0), (run.RowsRead, run.RowsSucceeded, run.RowsFailed, run.RowsSkipped));

        var error = Assert.Single(f.Sync.Errors);
        Assert.Equal("2", error.SourceKey);
        Assert.Equal("PICKLIST_CODE_UNMAPPED", error.ErrorCode);
        Assert.Null(error.NextRetryAt);   // a data error is not retried automatically

        Assert.Equal(new[] { "1", "3" }, f.Writer.Calls.Single().Select(r => (string)r["SourceId__c"]!));
    }

    [Fact]
    public async Task A_record_salesforce_rejects_becomes_an_error_and_has_no_id_saved()
    {
        var f = new Fixture();
        f.AddRows(Row(1, "A Ltd"), Row(2, "B Ltd"), Row(3, "C Ltd"));
        f.Writer.FailKeys.Add("2");
        f.Writer.FailCode = "REQUIRED_FIELD_MISSING";

        var run = await f.RunAsync(PushMode.Full);

        Assert.Equal("PartiallyFailed", run.Status);
        Assert.Equal((3, 2, 1, 0), (run.RowsRead, run.RowsSucceeded, run.RowsFailed, run.RowsSkipped));
        Assert.Equal("REQUIRED_FIELD_MISSING", Assert.Single(f.Sync.Errors).ErrorCode);
        Assert.False(f.Sync.IdMap.ContainsKey("2"));
        Assert.True(f.Sync.IdMap.ContainsKey("1") && f.Sync.IdMap.ContainsKey("3"));
        // The failed row is tracked in SyncError, so the watermark moves past it.
        Assert.Equal(Version(3), f.Sync.Watermarks[(MappingId, "Push")]);
    }

    [Fact]
    public async Task A_transient_salesforce_error_gets_a_retry_time()
    {
        var f = new Fixture();
        f.AddRows(Row(1, "A Ltd"));
        f.Writer.FailKeys.Add("1");
        f.Writer.FailCode = "UNABLE_TO_LOCK_ROW";

        await f.RunAsync(PushMode.Full);

        var error = Assert.Single(f.Sync.Errors);
        Assert.NotNull(error.NextRetryAt);
        Assert.True(error.NextRetryAt > DateTime.UtcNow);
    }

    [Fact]
    public async Task A_record_apex_rejects_is_not_sent()
    {
        var f = new Fixture();
        f.AddRows(Row(1, "A Ltd"), Row(2, "Contoso Ltd"));
        f.Apex.Invalid["2"] = "Possible duplicate of 001000000000001AAA";

        var run = await f.RunAsync(PushMode.Full);

        Assert.Equal((2, 1, 1, 0), (run.RowsRead, run.RowsSucceeded, run.RowsFailed, run.RowsSkipped));
        var error = Assert.Single(f.Sync.Errors);
        Assert.Equal("APEX_VALIDATION", error.ErrorCode);
        Assert.Contains("duplicate", error.ErrorMessage);
        Assert.Equal("1", Assert.Single(Assert.Single(f.Writer.Calls))["SourceId__c"]);
    }

    [Fact]
    public async Task Apex_validation_can_be_turned_off()
    {
        var f = new Fixture(useApex: false);
        f.AddRows(Row(1, "A Ltd"));

        await f.RunAsync(PushMode.Full);

        Assert.Equal(0, f.Apex.Calls);
        Assert.Single(f.Writer.Calls);
    }

    [Fact]
    public async Task Rows_are_sent_in_batches_and_the_watermark_ends_at_the_last_row()
    {
        var f = new Fixture(batchSize: 2);
        f.AddRows(Row(1, "A"), Row(2, "B"), Row(3, "C"), Row(4, "D"), Row(5, "E"));

        var run = await f.RunAsync(PushMode.Full);

        Assert.Equal(new[] { 2, 2, 1 }, f.Writer.Calls.Select(c => c.Count));
        Assert.Equal(5, run.RowsRead);
        Assert.Equal(5, run.RowsSucceeded);
        Assert.Equal(Version(5), f.Sync.Watermarks[(MappingId, "Push")]);
    }

    [Fact]
    public async Task A_failure_of_the_whole_run_closes_it_as_failed_and_keeps_the_watermark()
    {
        var f = new Fixture();
        f.AddRows(Row(1, "A Ltd"));
        f.Writer.Throw = new SalesforceCallException("REQUEST_LIMIT_EXCEEDED", "The daily API limit was reached.");

        var run = await f.RunAsync(PushMode.Full);

        Assert.Equal("Failed", run.Status);
        var error = Assert.Single(f.Sync.Errors);
        Assert.Equal("(run)", error.SourceKey);
        Assert.Equal("REQUEST_LIMIT_EXCEEDED", error.ErrorCode);
        Assert.Empty(f.Sync.Watermarks);   // the batch will be read again next time
    }

    [Fact]
    public async Task A_mapping_that_no_longer_matches_the_schemas_fails_the_run_before_anything_is_sent()
    {
        // Required field "Name" has no rule any more.
        var broken = Mapping(MappingStatus.Approved) with
        {
            Rules = new[]
            {
                Rule(1, "CustomerId", "SourceId__c", new TransformSpec()),
                Rule(3, "Status", "Type", new TransformSpec(TransformType.PicklistMap, new Dictionary<string, string> { ["A"] = "Customer" }))
            }
        };
        var f = new Fixture(mapping: broken);
        f.AddRows(Row(1, "A Ltd"));

        var run = await f.RunAsync(PushMode.Full);

        Assert.Equal("Failed", run.Status);
        Assert.Equal("MAPPING_INVALID", Assert.Single(f.Sync.Errors).ErrorCode);
        Assert.Empty(f.Writer.Calls);
    }

    // ---------- start rules ----------

    [Theory]
    [InlineData(MappingStatus.Draft, PushMode.DryRun)]
    [InlineData(MappingStatus.Retired, PushMode.DryRun)]
    [InlineData(MappingStatus.Draft, PushMode.Full)]
    [InlineData(MappingStatus.Validated, PushMode.Full)]
    [InlineData(MappingStatus.Validated, PushMode.Incremental)]
    [InlineData(MappingStatus.Retired, PushMode.Incremental)]
    public async Task Start_is_refused_when_the_mapping_state_does_not_allow_the_mode(MappingStatus status, PushMode mode)
    {
        var f = new Fixture(status);

        await Assert.ThrowsAsync<MappingConflictException>(() =>
            f.Service.StartAsync(new PushRunCommand(MappingId, mode, PushFilter.None, "tester", Guid.NewGuid())));

        Assert.Empty(f.Queue.Jobs);
    }

    [Theory]
    [InlineData(MappingStatus.Validated, PushMode.DryRun)]
    [InlineData(MappingStatus.Approved, PushMode.DryRun)]
    [InlineData(MappingStatus.Approved, PushMode.Incremental)]
    [InlineData(MappingStatus.Approved, PushMode.Full)]
    public async Task Start_is_accepted_and_queues_the_run(MappingStatus status, PushMode mode)
    {
        var f = new Fixture(status);

        var runId = await f.Service.StartAsync(new PushRunCommand(MappingId, mode, PushFilter.None, "tester", Guid.NewGuid()));

        Assert.Equal(runId, Assert.Single(f.Queue.Jobs).RunId);
        Assert.Equal("Running", (await f.Sync.GetRunAsync(runId))!.Status);
    }

    [Fact]
    public async Task A_second_run_of_the_same_mapping_is_refused_while_one_is_running()
    {
        var f = new Fixture();
        f.Sync.RunningExists = true;

        await Assert.ThrowsAsync<MappingConflictException>(() =>
            f.Service.StartAsync(new PushRunCommand(MappingId, PushMode.Full, PushFilter.None, "tester", Guid.NewGuid())));
    }

    [Fact]
    public async Task Unknown_mapping_and_unknown_run_are_not_found()
    {
        var noMapping = new Fixture(missingMapping: true);
        await Assert.ThrowsAsync<MappingNotFoundException>(() =>
            noMapping.Service.StartAsync(new PushRunCommand(MappingId, PushMode.Full, PushFilter.None, "tester", Guid.NewGuid())));

        var noRun = new Fixture();
        await Assert.ThrowsAsync<MappingNotFoundException>(() => noRun.Service.GetRunAsync(Guid.NewGuid()));
    }

    // ---------- hashing ----------

    [Fact]
    public void Hash_ignores_field_order_and_changes_with_values()
    {
        var a = new Dictionary<string, object?> { ["Name"] = "Acme", ["Type"] = "Customer" };
        var b = new Dictionary<string, object?> { ["Type"] = "Customer", ["Name"] = "Acme" };
        var c = new Dictionary<string, object?> { ["Name"] = "Acme Ltd", ["Type"] = "Customer" };

        Assert.Equal(PayloadHasher.Hash(a), PayloadHasher.Hash(b));
        Assert.NotEqual(PayloadHasher.Hash(a), PayloadHasher.Hash(c));
        Assert.Equal(32, PayloadHasher.Hash(a).Length);
    }

    // ---------- fakes ----------

    private sealed class FakeSource : ISourceSchemaReader
    {
        public Task<SchemaObject> ReadAsync(string name, CancellationToken ct = default) => Task.FromResult(Source);
    }

    private sealed class FakeTarget : ISalesforceSchemaReader
    {
        public Task<SchemaObject> ReadAsync(string name, CancellationToken ct = default) => Task.FromResult(Target);
    }

    private sealed class FakeQueue : IPushJobQueue
    {
        public List<PushJob> Jobs { get; } = new();

        public ValueTask EnqueueAsync(PushJob job, CancellationToken ct = default)
        {
            Jobs.Add(job);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeMappingStore : IMappingStore
    {
        private readonly StoredMapping? _mapping;
        public FakeMappingStore(StoredMapping? mapping) => _mapping = mapping;

        public Task<StoredMapping?> GetAsync(Guid mappingId, CancellationToken ct = default) => Task.FromResult(_mapping);
        public Task<StoredMapping> CreateVersionAsync(NewMappingVersion version, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MappingHeader>> ListAsync(MappingFilter filter, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PromptHistoryItem>> GetPromptsAsync(Guid mappingId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StoredMapping> UpdateRuleAsync(Guid mappingId, long ruleId, RuleEdit edit, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TrySetStatusAsync(Guid mappingId, MappingStatus from, MappingStatus to, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StoredMapping> ApproveAsync(Guid mappingId, string approvedBy, CancellationToken ct = default) => throw new NotSupportedException();
    }

    // Serves rows in rowversion order and honours the "changed since" filter, like the SQL reader does.
    private sealed class FakeRows : ISourceRowReader
    {
        public List<SourceRow> All { get; } = new();

        public Task<IReadOnlyList<SourceRow>> ReadAsync(SourceRowQuery query, CancellationToken ct = default)
        {
            var since = query.Filter.ChangedSinceRowVersion;
            IReadOnlyList<SourceRow> rows = All
                .Where(r => since is null || r.RowVersion.AsSpan().SequenceCompareTo(since) > 0)
                .Take(query.Limit)
                .ToList();
            return Task.FromResult(rows);
        }
    }

    private sealed class FakeWriter : ISalesforceWriter
    {
        public List<List<IReadOnlyDictionary<string, object?>>> Calls { get; } = new();
        public HashSet<string> FailKeys { get; } = new();
        public string FailCode { get; set; } = "REQUIRED_FIELD_MISSING";
        public Exception? Throw { get; set; }

        public Task<IReadOnlyList<UpsertOutcome>> UpsertAsync(
            string salesforceObject, string externalIdField,
            IReadOnlyList<IReadOnlyDictionary<string, object?>> records, CancellationToken ct = default)
        {
            if (Throw is not null) throw Throw;

            Calls.Add(records.ToList());

            IReadOnlyList<UpsertOutcome> outcomes = records.Select(r =>
            {
                var key = (string)r[externalIdField]!;
                return FailKeys.Contains(key)
                    ? new UpsertOutcome(false, null, false, FailCode, "Salesforce said no.")
                    : new UpsertOutcome(true, "001" + key.PadLeft(15, '0'), true, null, null);
            }).ToList();

            return Task.FromResult(outcomes);
        }
    }

    private sealed class FakeRecordValidator : ISalesforceRecordValidator
    {
        public Dictionary<string, string> Invalid { get; } = new();
        public int Calls { get; private set; }

        public Task<IReadOnlyList<RecordCheck>> ValidateAsync(
            string salesforceObject, IReadOnlyList<IReadOnlyDictionary<string, object?>> records, CancellationToken ct = default)
        {
            Calls++;
            IReadOnlyList<RecordCheck> checks = records.Select(r =>
            {
                var key = (string)r["SourceId__c"]!;
                return Invalid.TryGetValue(key, out var message)
                    ? new RecordCheck(key, false, new[] { message })
                    : new RecordCheck(key, true, Array.Empty<string>());
            }).ToList();
            return Task.FromResult(checks);
        }
    }

    private sealed class FakeSyncStore : ISyncStore
    {
        public Dictionary<Guid, SyncRunRecord> Runs { get; } = new();
        public List<NewSyncError> Errors { get; } = new();
        public Dictionary<(Guid, string), byte[]> Watermarks { get; } = new();
        public Dictionary<string, IdMapEntry> IdMap { get; } = new();
        public bool RunningExists { get; set; }

        public Task<bool> TryCreateRunAsync(NewSyncRun run, CancellationToken ct = default)
        {
            if (RunningExists) return Task.FromResult(false);

            Runs[run.RunId] = new SyncRunRecord(run.RunId, run.MappingId, run.Direction, run.Mode, run.FilterJson,
                DateTime.UtcNow, null, "Running", 0, 0, 0, 0, run.TriggeredBy, run.RequestedBy);
            return Task.FromResult(true);
        }

        public Task UpdateRunAsync(Guid runId, RunCounters c, string? filterJson, CancellationToken ct = default)
        {
            Runs[runId] = Runs[runId] with
            {
                RowsRead = c.Read, RowsSucceeded = c.Succeeded, RowsFailed = c.Failed, RowsSkipped = c.Skipped,
                FilterJson = filterJson ?? Runs[runId].FilterJson
            };
            return Task.CompletedTask;
        }

        public Task CompleteRunAsync(Guid runId, string status, RunCounters c, string? filterJson, CancellationToken ct = default)
        {
            Runs[runId] = Runs[runId] with
            {
                Status = status, EndedAt = DateTime.UtcNow,
                RowsRead = c.Read, RowsSucceeded = c.Succeeded, RowsFailed = c.Failed, RowsSkipped = c.Skipped,
                FilterJson = filterJson ?? Runs[runId].FilterJson
            };
            return Task.CompletedTask;
        }

        public Task<int> AbandonRunningRunsAsync(CancellationToken ct = default) => Task.FromResult(0);

        public Task AddErrorsAsync(Guid runId, IReadOnlyCollection<NewSyncError> errors, CancellationToken ct = default)
        {
            Errors.AddRange(errors);
            return Task.CompletedTask;
        }

        public Task<SyncRunRecord?> GetRunAsync(Guid runId, CancellationToken ct = default) =>
            Task.FromResult(Runs.TryGetValue(runId, out var run) ? run : null);

        public Task<IReadOnlyList<SyncRunRecord>> ListRunsAsync(RunFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SyncRunRecord>>(Runs.Values.ToList());

        public Task<IReadOnlyList<SyncErrorRecord>> GetErrorsAsync(Guid runId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SyncErrorRecord>>(Array.Empty<SyncErrorRecord>());

        public Task<byte[]?> GetWatermarkAsync(Guid mappingId, string direction, CancellationToken ct = default) =>
            Task.FromResult(Watermarks.TryGetValue((mappingId, direction), out var w) ? w : null);

        public Task SetWatermarkAsync(Guid mappingId, string direction, byte[] rowVersion, CancellationToken ct = default)
        {
            Watermarks[(mappingId, direction)] = rowVersion;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyDictionary<string, IdMapEntry>> GetIdMapAsync(
            string sourceTable, string salesforceObject, IReadOnlyCollection<string> sourceKeys, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, IdMapEntry>>(
                IdMap.Where(kv => sourceKeys.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value));

        public Task SaveIdMapAsync(
            string sourceTable, string salesforceObject, IReadOnlyCollection<IdMapEntry> entries, CancellationToken ct = default)
        {
            foreach (var e in entries) IdMap[e.SourceKey] = e;
            return Task.CompletedTask;
        }
    }
}
