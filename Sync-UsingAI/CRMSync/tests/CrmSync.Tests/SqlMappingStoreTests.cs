using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;
using CrmSync.Infrastructure.Sql;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace CrmSync.Tests;

// Needs the sync tables and the SourceDb secret.   dotnet test --filter "Category=Database"
// The test uses its own unique source table name and deletes its rows at the end.
[Trait("Category", "Database")]
public class SqlMappingStoreTests
{
    private static MappingDraft Draft(string table, TransformSpec statusTransform) => new(
        table, "Account", "SourceId__c",
        new[]
        {
            new MappingRuleDraft("CustomerId", "SourceId__c", new TransformSpec(), 0.99m, "pk"),
            new MappingRuleDraft("CompanyName", "Name", new TransformSpec(TransformType.Trim), 0.97m, "name"),
            new MappingRuleDraft("Status", "Type", statusTransform, 0.62m, "codes")
        },
        new[] { "InternalNotes" });

    [Fact]
    public async Task Versions_rules_prompts_and_approval_round_trip()
    {
        var db = TestConfig.Build().GetSection(SourceDbOptions.SectionName).Get<SourceDbOptions>()
                 ?? throw new InvalidOperationException("SourceDb section not found in user secrets.");
        var store = new SqlMappingStore(Options.Create(db));

        var table = "dbo.StoreTest_" + Guid.NewGuid().ToString("N");

        try
        {
            var picklist = new TransformSpec(TransformType.PicklistMap,
                new Dictionary<string, string> { ["A"] = "Customer", ["P"] = "Prospect" });

            // ---- create version 1 and 2 ----
            var v1 = await store.CreateVersionAsync(new NewMappingVersion(
                Draft(table, picklist), "LLM", "test-model", "tester", "Generate", "first", null));

            Assert.Equal(1, v1.Header.Version);
            Assert.Equal(MappingStatus.Draft, v1.Header.Status);
            Assert.Equal(3, v1.Rules.Count);
            Assert.Equal(new[] { "InternalNotes" }, v1.UnmappedColumns);

            var status = v1.Rules.Single(r => r.Rule.SourceColumn == "Status").Rule;
            Assert.Equal(TransformType.PicklistMap, status.Transform.Type);
            Assert.Equal("Prospect", status.Transform.Map!["P"]);
            Assert.Equal(0.62m, status.Confidence);

            var v2 = await store.CreateVersionAsync(new NewMappingVersion(
                Draft(table, picklist), "LLM", "test-model", "tester", "Refine", "second",
                new HashSet<string> { "Status" }));

            Assert.Equal(2, v2.Header.Version);
            Assert.Equal("Status", Assert.Single(v2.Rules, r => r.ChangedByRefine).Rule.SourceColumn);

            // ---- lists and prompt history ----
            var list = await store.ListAsync(new MappingFilter(SourceTable: table));
            Assert.Equal(new[] { 2, 1 }, list.Select(h => h.Version));

            var prompts = await store.GetPromptsAsync(v2.Header.MappingId);
            Assert.Equal(new[] { "Generate", "Refine" }, prompts.Select(p => p.Kind));
            Assert.Equal(new[] { "first", "second" }, prompts.Select(p => p.Instruction));

            // ---- edit and reject rules on version 1 ----
            var nameRule = v1.Rules.Single(r => r.Rule.SourceColumn == "CompanyName");
            var edited = await store.UpdateRuleAsync(v1.Header.MappingId, nameRule.RuleId,
                new RuleEdit(RuleAction.Edit, "Name", new TransformSpec(TransformType.Truncate)));
            var editedRule = edited.Rules.Single(r => r.RuleId == nameRule.RuleId);
            Assert.Equal(ReviewStatus.Edited, editedRule.ReviewStatus);
            Assert.Equal(TransformType.Truncate, editedRule.Rule.Transform.Type);

            var statusRule = v1.Rules.Single(r => r.Rule.SourceColumn == "Status");
            var rejected = await store.UpdateRuleAsync(v1.Header.MappingId, statusRule.RuleId, new RuleEdit(RuleAction.Reject));
            var asDraft = rejected.ToDraft();
            Assert.Equal(2, asDraft.Rules.Count);
            Assert.Contains("Status", asDraft.UnmappedColumns);
            Assert.Contains("InternalNotes", asDraft.UnmappedColumns);

            await Assert.ThrowsAsync<MappingNotFoundException>(() =>
                store.UpdateRuleAsync(v1.Header.MappingId, long.MaxValue, new RuleEdit(RuleAction.Accept)));

            // ---- approve: only a Validated mapping ----
            await Assert.ThrowsAsync<MappingConflictException>(() => store.ApproveAsync(v1.Header.MappingId, "boss"));

            Assert.True(await store.TrySetStatusAsync(v1.Header.MappingId, MappingStatus.Draft, MappingStatus.Validated));
            Assert.False(await store.TrySetStatusAsync(v1.Header.MappingId, MappingStatus.Draft, MappingStatus.Validated));

            var approved1 = await store.ApproveAsync(v1.Header.MappingId, "boss");
            Assert.Equal(MappingStatus.Approved, approved1.Header.Status);
            Assert.Equal("boss", approved1.Header.ApprovedBy);
            Assert.NotNull(approved1.Header.ApprovedAt);

            // an approved mapping cannot be changed
            await Assert.ThrowsAsync<MappingConflictException>(() =>
                store.UpdateRuleAsync(v1.Header.MappingId, nameRule.RuleId, new RuleEdit(RuleAction.Accept)));

            // ---- approving version 2 retires version 1 ----
            Assert.True(await store.TrySetStatusAsync(v2.Header.MappingId, MappingStatus.Draft, MappingStatus.Validated));
            await store.ApproveAsync(v2.Header.MappingId, "boss");

            Assert.Equal(MappingStatus.Retired, (await store.GetAsync(v1.Header.MappingId))!.Header.Status);
            Assert.Equal(MappingStatus.Approved, (await store.GetAsync(v2.Header.MappingId))!.Header.Status);

            var approvedOnly = await store.ListAsync(new MappingFilter(SourceTable: table, Status: MappingStatus.Approved));
            Assert.Equal(v2.Header.MappingId, Assert.Single(approvedOnly).MappingId);

            // a retired version cannot be approved again
            await Assert.ThrowsAsync<MappingConflictException>(() => store.ApproveAsync(v1.Header.MappingId, "boss"));

            Assert.Null(await store.GetAsync(Guid.NewGuid()));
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
DELETE p FROM sync.PromptSession p JOIN sync.FieldMapping m ON m.MappingId = p.MappingId WHERE m.SourceTable = @t;
DELETE r FROM sync.MappingRule r JOIN sync.FieldMapping m ON m.MappingId = r.MappingId WHERE m.SourceTable = @t;
DELETE FROM sync.FieldMapping WHERE SourceTable = @t;", conn);
        cmd.Parameters.AddWithValue("@t", table);
        await cmd.ExecuteNonQueryAsync();
    }
}
