using CrmSync.Application.Abstractions;
using CrmSync.Application.Mapping;
using CrmSync.Application.Sync;
using CrmSync.Domain.Mapping;
using CrmSync.Domain.Schema;
using Xunit;

namespace CrmSync.Tests;

public class PushServicePreviewTests
{
    private static readonly Guid MappingId = Guid.NewGuid();

    private static SchemaField Col(string name, string type, int? length = null, bool pk = false) =>
        new(name, name, type, length, !pk, false, true, true, Array.Empty<string>(), false, pk);

    private static readonly SchemaObject Source = new("dbo.Customer", new[]
    {
        Col("CustomerId", "int", pk: true),
        Col("CompanyName", "nvarchar", 120),
        Col("Phone", "nvarchar", 40),
        Col("InternalNotes", "nvarchar"),
        Col("RowVer", "rowversion")
    }, "CustomerId");

    private static readonly SchemaObject Target = new("Account", new[]
    {
        new SchemaField("Name", "Name", "string", 255, false, true, true, true, Array.Empty<string>()),
        new SchemaField("Phone", "Phone", "phone", 40, true, false, true, true, Array.Empty<string>()),
        new SchemaField("SourceId__c", "SourceId", "string", 80, true, false, true, true, Array.Empty<string>(), IsExternalId: true)
    }, "SourceId__c");

    private static StoredMapping Mapping(MappingStatus status, params StoredRule[] rules) => new(
        new MappingHeader(MappingId, "dbo.Customer", "Account", "SourceId__c", 1, status, "LLM", "test", null, null, DateTime.UtcNow),
        rules,
        Array.Empty<string>());

    private static StoredRule Rule(long id, string column, string? target, string review = ReviewStatus.Pending) =>
        new(id, new MappingRuleDraft(column, target, new TransformSpec(), 0.95m, null), review, false);

    private static StoredMapping GoodMapping(MappingStatus status) => Mapping(status,
        Rule(1, "CustomerId", "SourceId__c"),
        Rule(2, "CompanyName", "Name"),
        Rule(3, "Phone", "Phone"),
        Rule(4, "InternalNotes", null));

    private static (PushService Service, FakeRows Rows) Create(StoredMapping? mapping)
    {
        var rows = new FakeRows();
        var service = new PushService(new FakeStore(mapping), new FakeSource(), new FakeTarget(), rows, new MappingValidator());
        return (service, rows);
    }

    private static PushPreviewCommand Command(int limit = 10, PushFilter? filter = null) =>
        new(MappingId, filter ?? PushFilter.None, limit, "tester", Guid.NewGuid());

    [Fact]
    public async Task Draft_mapping_cannot_be_previewed()
    {
        var (service, _) = Create(GoodMapping(MappingStatus.Draft));
        await Assert.ThrowsAsync<MappingConflictException>(() => service.PreviewAsync(Command()));
    }

    [Fact]
    public async Task Unknown_mapping_is_not_found()
    {
        var (service, _) = Create(null);
        await Assert.ThrowsAsync<MappingNotFoundException>(() => service.PreviewAsync(Command()));
    }

    [Theory]
    [InlineData(MappingStatus.Validated)]
    [InlineData(MappingStatus.Approved)]
    public async Task Validated_and_approved_mappings_can_be_previewed(MappingStatus status)
    {
        var (service, rows) = Create(GoodMapping(status));
        rows.Result = new[]
        {
            new SourceRow("1", new Dictionary<string, object?>
                { ["CustomerId"] = 1, ["CompanyName"] = "Northwind", ["Phone"] = "+1-555-0100" }, null)
        };

        var preview = await service.PreviewAsync(Command());

        var record = Assert.Single(preview.Records);
        Assert.Equal("1", record.SourceKey);
        Assert.Equal("Northwind", record.Payload["Name"]);
        Assert.Equal("1", record.Payload["SourceId__c"]);
        Assert.Equal("+9-999-9999", record.Payload["Phone"]);   // phone is masked in the preview
        Assert.Empty(record.Issues);
    }

    [Fact]
    public async Task Only_mapped_columns_are_read_and_the_limit_is_capped_at_ten()
    {
        var (service, rows) = Create(GoodMapping(MappingStatus.Approved));

        await service.PreviewAsync(Command(limit: 500));

        Assert.NotNull(rows.LastQuery);
        Assert.Equal(10, rows.LastQuery!.Limit);
        Assert.DoesNotContain("InternalNotes", rows.LastQuery.Columns);
        Assert.Contains("CompanyName", rows.LastQuery.Columns);
    }

    [Fact]
    public async Task A_rejected_rule_is_not_read()
    {
        var mapping = Mapping(MappingStatus.Validated,
            Rule(1, "CustomerId", "SourceId__c"),
            Rule(2, "CompanyName", "Name"),
            Rule(3, "Phone", "Phone", ReviewStatus.Rejected));
        var (service, rows) = Create(mapping);

        await service.PreviewAsync(Command());

        Assert.DoesNotContain("Phone", rows.LastQuery!.Columns);
    }

    // ---------- fakes ----------

    private sealed class FakeRows : ISourceRowReader
    {
        public IReadOnlyList<SourceRow> Result { get; set; } = Array.Empty<SourceRow>();
        public SourceRowQuery? LastQuery { get; private set; }

        public Task<IReadOnlyList<SourceRow>> ReadAsync(SourceRowQuery query, CancellationToken ct = default)
        {
            LastQuery = query;
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeSource : ISourceSchemaReader
    {
        public Task<SchemaObject> ReadAsync(string name, CancellationToken ct = default) => Task.FromResult(Source);
    }

    private sealed class FakeTarget : ISalesforceSchemaReader
    {
        public Task<SchemaObject> ReadAsync(string name, CancellationToken ct = default) => Task.FromResult(Target);
    }

    private sealed class FakeStore : IMappingStore
    {
        private readonly StoredMapping? _mapping;
        public FakeStore(StoredMapping? mapping) => _mapping = mapping;

        public Task<StoredMapping?> GetAsync(Guid mappingId, CancellationToken ct = default) => Task.FromResult(_mapping);

        public Task<StoredMapping> CreateVersionAsync(NewMappingVersion version, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MappingHeader>> ListAsync(MappingFilter filter, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PromptHistoryItem>> GetPromptsAsync(Guid mappingId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StoredMapping> UpdateRuleAsync(Guid mappingId, long ruleId, RuleEdit edit, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TrySetStatusAsync(Guid mappingId, MappingStatus from, MappingStatus to, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StoredMapping> ApproveAsync(Guid mappingId, string approvedBy, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
