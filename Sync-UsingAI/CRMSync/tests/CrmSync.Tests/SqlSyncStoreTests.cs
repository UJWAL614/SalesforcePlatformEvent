using CrmSync.Application.Abstractions;
using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;
using CrmSync.Infrastructure.Sql;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace CrmSync.Tests;

// Needs the sync tables and the SourceDb secret.   dotnet test --filter "Category=Database"
// Uses its own unique source table name and deletes everything it created.
[Trait("Category", "Database")]
public class SqlSyncStoreTests
{
    [Fact]
    public async Task Runs_errors_watermark_and_id_links_round_trip()
    {
        var db = TestConfig.Build().GetSection(SourceDbOptions.SectionName).Get<SourceDbOptions>()
                 ?? throw new InvalidOperationException("SourceDb section not found in user secrets.");
        var options = Options.Create(db);
        var mappings = new SqlMappingStore(options);
        var sync = new SqlSyncStore(options);

        var table = "dbo.SyncStoreTest_" + Guid.NewGuid().ToString("N");

        try
        {
            // A run needs a mapping to point at (foreign key).
            var mapping = await mappings.CreateVersionAsync(new NewMappingVersion(
                new MappingDraft(table, "Account", "SourceId__c",
                    new[] { new MappingRuleDraft("CustomerId", "SourceId__c", new TransformSpec(), 0.99m, "pk") },
                    Array.Empty<string>()),
                "Manual", null, "tester", null, null, null));
            var mappingId = mapping.Header.MappingId;

            // ---- runs: only one Running run per mapping and direction ----
            var runId = Guid.NewGuid();
            Assert.True(await sync.TryCreateRunAsync(new NewSyncRun(runId, mappingId, "Push", "Full", "{\"filter\":{}}", "Manual", "tester")));
            Assert.False(await sync.TryCreateRunAsync(new NewSyncRun(Guid.NewGuid(), mappingId, "Push", "Full", null, "Manual", "tester")));

            await sync.UpdateRunAsync(runId, new RunCounters(10, 7, 1, 2), null);
            var running = (await sync.GetRunAsync(runId))!;
            Assert.Equal("Running", running.Status);
            Assert.Equal((10, 7, 1, 2), (running.RowsRead, running.RowsSucceeded, running.RowsFailed, running.RowsSkipped));
            Assert.Equal("{\"filter\":{}}", running.FilterJson);   // a null filter keeps the stored one

            await sync.CompleteRunAsync(runId, "PartiallyFailed", new RunCounters(10, 7, 1, 2), "{\"dryRun\":null}");
            var done = (await sync.GetRunAsync(runId))!;
            Assert.Equal("PartiallyFailed", done.Status);
            Assert.NotNull(done.EndedAt);

            // once it has finished, a new run can start
            Assert.True(await sync.TryCreateRunAsync(new NewSyncRun(Guid.NewGuid(), mappingId, "Push", "Incremental", null, "Manual", "tester")));

            var listed = await sync.ListRunsAsync(new RunFilter("Push", null, 1, 50));
            Assert.Contains(listed, r => r.RunId == runId);

            // ---- errors ----
            await sync.AddErrorsAsync(runId, new[]
            {
                new NewSyncError("7", "REQUIRED_FIELD_MISSING", "Name is required", "{\"Name\":null}", null),
                new NewSyncError("8", "UNABLE_TO_LOCK_ROW", "row locked", null, DateTime.UtcNow.AddMinutes(5))
            });
            var errors = await sync.GetErrorsAsync(runId);
            Assert.Equal(new[] { "7", "8" }, errors.Select(e => e.SourceKey));
            Assert.Equal("Open", errors[0].Status);
            Assert.Null(errors[0].NextRetryAt);
            Assert.NotNull(errors[1].NextRetryAt);

            // ---- watermark ----
            Assert.Null(await sync.GetWatermarkAsync(mappingId, "Push"));
            var first = new byte[] { 0, 0, 0, 0, 0, 0, 0, 5 };
            var second = new byte[] { 0, 0, 0, 0, 0, 0, 1, 0 };
            await sync.SetWatermarkAsync(mappingId, "Push", first);
            Assert.Equal(first, await sync.GetWatermarkAsync(mappingId, "Push"));
            await sync.SetWatermarkAsync(mappingId, "Push", second);   // update, not a second row
            Assert.Equal(second, await sync.GetWatermarkAsync(mappingId, "Push"));

            // ---- id links and hashes ----
            var hash1 = Enumerable.Repeat((byte)1, 32).ToArray();
            var hash2 = Enumerable.Repeat((byte)2, 32).ToArray();
            await sync.SaveIdMapAsync(table, "Account", new[]
            {
                new IdMapEntry("1", "001000000000001AAA", hash1),
                new IdMapEntry("2", "001000000000002AAA", hash1)
            });
            await sync.SaveIdMapAsync(table, "Account", new[] { new IdMapEntry("2", "001000000000002AAA", hash2) });   // update

            var map = await sync.GetIdMapAsync(table, "Account", new[] { "1", "2", "3" });
            Assert.Equal(2, map.Count);
            Assert.Equal("001000000000001AAA", map["1"].SalesforceId);
            Assert.Equal(hash1, map["1"].RowHash);
            Assert.Equal(hash2, map["2"].RowHash);
        }
        finally
        {
            await CleanUpAsync(db.ConnectionString, table);
        }
    }

    private static async Task CleanUpAsync(string connectionString, string table)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(@"
DELETE FROM sync.SalesforceIdMap WHERE SourceTable = @t;
DELETE e FROM sync.SyncError e JOIN sync.SyncRun r ON r.RunId = e.RunId JOIN sync.FieldMapping m ON m.MappingId = r.MappingId WHERE m.SourceTable = @t;
DELETE w FROM sync.SyncWatermark w JOIN sync.FieldMapping m ON m.MappingId = w.MappingId WHERE m.SourceTable = @t;
DELETE r FROM sync.SyncRun r JOIN sync.FieldMapping m ON m.MappingId = r.MappingId WHERE m.SourceTable = @t;
DELETE p FROM sync.PromptSession p JOIN sync.FieldMapping m ON m.MappingId = p.MappingId WHERE m.SourceTable = @t;
DELETE r FROM sync.MappingRule r JOIN sync.FieldMapping m ON m.MappingId = r.MappingId WHERE m.SourceTable = @t;
DELETE FROM sync.FieldMapping WHERE SourceTable = @t;", conn);
        cmd.Parameters.AddWithValue("@t", table);
        await cmd.ExecuteNonQueryAsync();
    }
}
