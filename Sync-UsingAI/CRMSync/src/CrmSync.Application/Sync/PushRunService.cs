using System.Text.Json;
using CrmSync.Application.Abstractions;
using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;
using CrmSync.Domain.Schema;

namespace CrmSync.Application.Sync;

/// <summary>
/// Push rules from the design document (section 11): read changed rows, build one payload per row, skip rows whose
/// hash did not change, Apex-validate, upsert on the External ID, save the Salesforce Id and hash, then move the
/// watermark. A dry run stops before the upsert and reports counts. One bad row never stops the others.
/// </summary>
public sealed class PushRunService : IPushRunService
{
    private const string Direction = "Push";

    // Salesforce codes where trying again later can help; everything else is a data error for a person to fix.
    private static readonly HashSet<string> TransientCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "UNABLE_TO_LOCK_ROW", "SERVER_UNAVAILABLE", "REQUEST_RUNNING_TOO_LONG"
    };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IMappingStore _mappings;
    private readonly ISyncStore _sync;
    private readonly ISourceSchemaReader _sourceSchema;
    private readonly ISalesforceSchemaReader _targetSchema;
    private readonly ISourceRowReader _rows;
    private readonly IMappingValidator _mappingValidator;
    private readonly ISalesforceWriter _writer;
    private readonly ISalesforceRecordValidator _recordValidator;
    private readonly IPushJobQueue _queue;
    private readonly PushRunOptions _options;

    public PushRunService(
        IMappingStore mappings,
        ISyncStore sync,
        ISourceSchemaReader sourceSchema,
        ISalesforceSchemaReader targetSchema,
        ISourceRowReader rows,
        IMappingValidator mappingValidator,
        ISalesforceWriter writer,
        ISalesforceRecordValidator recordValidator,
        IPushJobQueue queue,
        PushRunOptions options)
    {
        _mappings = mappings;
        _sync = sync;
        _sourceSchema = sourceSchema;
        _targetSchema = targetSchema;
        _rows = rows;
        _mappingValidator = mappingValidator;
        _writer = writer;
        _recordValidator = recordValidator;
        _queue = queue;
        _options = options;
    }

    // ---------- start ----------

    public async Task<Guid> StartAsync(PushRunCommand command, CancellationToken ct = default)
    {
        var mapping = await _mappings.GetAsync(command.MappingId, ct)
                      ?? throw new MappingNotFoundException($"Mapping {command.MappingId} was not found.");

        var status = mapping.Header.Status;
        var version = mapping.Header.Version;

        if (command.Mode == PushMode.DryRun)
        {
            if (status is not (MappingStatus.Validated or MappingStatus.Approved))
                throw new MappingConflictException($"Version {version} is {status}. A dry run needs a Validated or Approved mapping.");
        }
        else if (status != MappingStatus.Approved)
        {
            throw new MappingConflictException($"Version {version} is {status}. Only an Approved mapping can be pushed.");
        }

        var runId = Guid.NewGuid();

        var created = await _sync.TryCreateRunAsync(new NewSyncRun(
            runId, command.MappingId, Direction, command.Mode.ToString(),
            RunJson(command.Filter, null), command.TriggeredBy, command.RequestedBy), ct);

        if (!created)
            throw new MappingConflictException("A push for this mapping is already running. Wait for it to finish.");

        try
        {
            await _queue.EnqueueAsync(new PushJob(runId, command), ct);
        }
        catch
        {
            await TryAsync(() => _sync.CompleteRunAsync(runId, "Failed", new RunCounters(0, 0, 0, 0), null, CancellationToken.None));
            throw;
        }

        return runId;
    }

    public async Task<RunDetails> GetRunAsync(Guid runId, CancellationToken ct = default)
    {
        var run = await _sync.GetRunAsync(runId, ct) ?? throw new MappingNotFoundException($"Run {runId} was not found.");
        return new RunDetails(run, await _sync.GetErrorsAsync(runId, ct));
    }

    public Task<IReadOnlyList<SyncRunRecord>> ListRunsAsync(RunFilter filter, CancellationToken ct = default) =>
        _sync.ListRunsAsync(filter with { Page = Math.Max(filter.Page, 1), PageSize = Math.Clamp(filter.PageSize, 1, 100) }, ct);

    // ---------- execute ----------

    private sealed class RunState
    {
        public int Read, Succeeded, Failed, Skipped, WouldCreate, WouldUpdate;
        public RunCounters Counters => new(Read, Succeeded, Failed, Skipped);
    }

    private sealed record Candidate(string Key, IReadOnlyDictionary<string, object?> Payload, byte[] Hash);

    private sealed record DryRunSummary(int WouldCreate, int WouldUpdate);

    public async Task ExecuteAsync(PushJob job, CancellationToken ct = default)
    {
        var state = new RunState();

        try
        {
            await RunAsync(job, state, ct);
        }
        catch (Exception ex)
        {
            // A failure of the whole run: record it, close the run as Failed, and leave the watermark where it was.
            var (code, message) = Classify(ex);
            await TryAsync(() => _sync.AddErrorsAsync(job.RunId,
                new[] { new NewSyncError("(run)", code, Limit(message, 2000), null, null) }, CancellationToken.None));
            await TryAsync(() => _sync.CompleteRunAsync(job.RunId, "Failed", state.Counters, null, CancellationToken.None));
        }
    }

    private async Task RunAsync(PushJob job, RunState state, CancellationToken ct)
    {
        var cmd = job.Command;
        var mapping = await _mappings.GetAsync(cmd.MappingId, ct)
                      ?? throw new MappingNotFoundException($"Mapping {cmd.MappingId} was not found.");
        var header = mapping.Header;
        var draft = mapping.ToDraft();

        var sourceTask = _sourceSchema.ReadAsync(header.SourceTable, ct);
        var targetTask = _targetSchema.ReadAsync(header.TargetObject, ct);
        await Task.WhenAll(sourceTask, targetTask);
        var source = await sourceTask;
        var target = await targetTask;

        if (source.KeyField is null)
            throw new ArgumentException($"'{source.Name}' needs a single-column primary key to be pushed.");
        if (source.Fields.All(f => f.DataType != "rowversion"))
            throw new ArgumentException($"'{source.Name}' needs a rowversion column to be pushed.");

        // The schemas may have changed since approval; fail clearly instead of sending bad data.
        var validation = _mappingValidator.Validate(draft, source, target);
        if (!validation.IsValid)
        {
            var first = string.Join(" ", validation.Errors.Take(3).Select(e => e.Message));
            await _sync.AddErrorsAsync(job.RunId, new[]
            {
                new NewSyncError("(mapping)", "MAPPING_INVALID",
                    Limit($"The mapping has {validation.ErrorCount} validation error(s) against the live schemas. {first}", 2000), null, null)
            }, ct);
            await _sync.CompleteRunAsync(job.RunId, "Failed", state.Counters, null, CancellationToken.None);
            return;
        }

        var existing = source.Fields.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var columns = draft.Rules
            .Where(r => r.TargetField is not null && existing.Contains(r.SourceColumn))
            .Select(r => r.SourceColumn)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Where to start: the user's own "changed since" and, unless this is a full push, the stored watermark.
        var since = cmd.Filter.ChangedSinceRowVersion;
        if (cmd.Mode != PushMode.Full)
            since = Later(since, await _sync.GetWatermarkAsync(cmd.MappingId, Direction, ct));

        var batchSize = Math.Clamp(_options.BatchSize, 1, 200);

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var rows = await _rows.ReadAsync(
                new SourceRowQuery(source, columns, cmd.Filter with { ChangedSinceRowVersion = since }, batchSize), ct);
            if (rows.Count == 0) break;

            await ProcessBatchAsync(job, header, draft, target, rows, state, ct);

            // Keyset paging: the next batch starts after the last rowversion of this one.
            var last = rows[^1].RowVersion
                       ?? throw new InvalidOperationException("A source row came back without a rowversion.");
            since = last;

            // Only after the whole batch is recorded, so a crash re-reads the batch instead of losing it.
            if (cmd.Mode != PushMode.DryRun)
                await _sync.SetWatermarkAsync(cmd.MappingId, Direction, last, ct);

            await _sync.UpdateRunAsync(job.RunId, state.Counters, null, ct);

            if (rows.Count < batchSize) break;
        }

        var summary = cmd.Mode == PushMode.DryRun
            ? RunJson(cmd.Filter, new DryRunSummary(state.WouldCreate, state.WouldUpdate))
            : null;

        await _sync.CompleteRunAsync(job.RunId, FinalStatus(cmd.Mode, state), state.Counters, summary, CancellationToken.None);
    }

    private async Task ProcessBatchAsync(
        PushJob job, MappingHeader header, MappingDraft draft, SchemaObject target,
        IReadOnlyList<SourceRow> rows, RunState state, CancellationToken ct)
    {
        var dryRun = job.Command.Mode == PushMode.DryRun;
        var errors = new List<NewSyncError>();
        var candidates = new List<Candidate>();

        state.Read += rows.Count;

        // 2. one payload per row; a row with an error is recorded and not sent
        foreach (var row in rows)
        {
            var built = PayloadBuilder.Build(draft, target, row);
            if (built.HasErrors)
            {
                errors.Add(DataError(built, target));
                state.Failed++;
                continue;
            }
            candidates.Add(new Candidate(row.Key, built.Payload, PayloadHasher.Hash(built.Payload)));
        }

        // 3. skip rows whose hash matches the last successful push
        var idMap = candidates.Count == 0
            ? new Dictionary<string, IdMapEntry>()
            : (IReadOnlyDictionary<string, IdMapEntry>)await _sync.GetIdMapAsync(
                header.SourceTable, header.TargetObject, candidates.Select(c => c.Key).ToList(), ct);

        var pending = new List<Candidate>();
        foreach (var c in candidates)
        {
            if (idMap.TryGetValue(c.Key, out var known) && known.RowHash.AsSpan().SequenceEqual(c.Hash))
                state.Skipped++;
            else
                pending.Add(c);
        }

        // 4. Apex validation (duplicates, required values); rejected rows are not sent
        if (pending.Count > 0 && _options.UseApexValidation)
        {
            var checks = await _recordValidator.ValidateAsync(header.TargetObject, pending.Select(p => p.Payload).ToList(), ct);

            var rejected = new Dictionary<string, RecordCheck>(StringComparer.OrdinalIgnoreCase);
            foreach (var check in checks.Where(c => !c.Valid))
                rejected.TryAdd(check.SourceId, check);

            foreach (var c in pending.Where(p => rejected.ContainsKey(p.Key)).ToList())
            {
                var check = rejected[c.Key];
                errors.Add(new NewSyncError(c.Key, "APEX_VALIDATION",
                    Limit(string.Join("; ", check.Errors), 2000), MaskedJson(c.Payload, target), null));
                state.Failed++;
                pending.Remove(c);
            }
        }

        if (dryRun)
        {
            // 8. a dry run stops here and only counts
            foreach (var c in pending)
            {
                if (idMap.ContainsKey(c.Key)) state.WouldUpdate++; else state.WouldCreate++;
                state.Succeeded++;
            }
        }
        else if (pending.Count > 0)
        {
            // 5. upsert on the External ID
            var outcomes = await _writer.UpsertAsync(
                header.TargetObject, header.ExternalIdField, pending.Select(p => p.Payload).ToList(), ct);

            if (outcomes.Count != pending.Count)
                throw new InvalidOperationException(
                    $"Salesforce answered {outcomes.Count} results for {pending.Count} records.");

            // 6. remember the Salesforce Id and the hash of what was sent
            var saved = new List<IdMapEntry>();
            for (var i = 0; i < pending.Count; i++)
            {
                var c = pending[i];
                var outcome = outcomes[i];

                if (outcome.Success && !string.IsNullOrEmpty(outcome.SalesforceId))
                {
                    saved.Add(new IdMapEntry(c.Key, outcome.SalesforceId!, c.Hash));
                    state.Succeeded++;
                }
                else
                {
                    var code = string.IsNullOrWhiteSpace(outcome.ErrorCode) ? "UNKNOWN_ERROR" : outcome.ErrorCode!;
                    DateTime? retryAt = TransientCodes.Contains(code) ? DateTime.UtcNow + _options.TransientRetryDelay : null;
                    errors.Add(new NewSyncError(c.Key, code, Limit(outcome.ErrorMessage ?? "Salesforce rejected the record.", 2000),
                        MaskedJson(c.Payload, target), retryAt));
                    state.Failed++;
                }
            }

            if (saved.Count > 0)
                await _sync.SaveIdMapAsync(header.SourceTable, header.TargetObject, saved, ct);
        }

        if (errors.Count > 0)
            await _sync.AddErrorsAsync(job.RunId, errors, ct);
    }

    // ---------- helpers ----------

    private static string FinalStatus(PushMode mode, RunState s)
    {
        if (mode == PushMode.DryRun || s.Failed == 0) return "Succeeded";
        return s.Succeeded + s.Skipped > 0 ? "PartiallyFailed" : "Failed";
    }

    private static (string Code, string Message) Classify(Exception ex) => ex switch
    {
        OperationCanceledException => ("RUN_CANCELLED", "The run was stopped because the service is shutting down. Start it again."),
        SalesforceCallException e => (e.Code, e.Message),
        ArgumentException e => ("RUN_INVALID", e.Message),
        _ => ("RUN_FAILED", $"{ex.GetType().Name}: {ex.Message}")
    };

    private static NewSyncError DataError(PayloadResult built, SchemaObject target)
    {
        var errors = built.Issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
        var message = string.Join(" ", errors.Select(e => e.Message).Distinct());
        return new NewSyncError(built.SourceKey, errors[0].Code, Limit(message, 2000), MaskedJson(built.Payload, target), null);
    }

    private static string MaskedJson(IReadOnlyDictionary<string, object?> payload, SchemaObject target) =>
        JsonSerializer.Serialize(PayloadMasker.Mask(payload, target), Json);

    private static string RunJson(PushFilter f, DryRunSummary? summary) => JsonSerializer.Serialize(new
    {
        filter = new
        {
            isActive = f.IsActive,
            keyFrom = f.KeyFrom,
            keyTo = f.KeyTo,
            changedSince = f.ChangedSinceRowVersion is null ? null : PushFilter.ToHex(f.ChangedSinceRowVersion)
        },
        dryRun = summary
    }, Json);

    private static byte[]? Later(byte[]? a, byte[]? b)
    {
        if (a is null) return b;
        if (b is null) return a;
        return a.AsSpan().SequenceCompareTo(b) >= 0 ? a : b;
    }

    private static string Limit(string text, int max) => text.Length <= max ? text : text[..max];

    // Recording the end of a run must not hide the real failure, so a failure here is ignored.
    private static async Task TryAsync(Func<Task> action)
    {
        try { await action(); } catch { /* nothing more can be done */ }
    }
}
