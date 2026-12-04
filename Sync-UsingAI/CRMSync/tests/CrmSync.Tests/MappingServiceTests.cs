using CrmSync.Application.Abstractions;
using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;
using CrmSync.Domain.Schema;
using Xunit;

namespace CrmSync.Tests;

// Pure unit tests: an in-memory store stands in for SQL Server, a fake generator for the LLM.
public class MappingServiceTests
{
    // ---------- test schemas and drafts ----------

    private static readonly SchemaObject Source = new("dbo.Customer", new[]
    {
        new SchemaField("CustomerId", "CustomerId", "int", null, false, false, true, true, Array.Empty<string>(), IsPrimaryKey: true),
        new SchemaField("CompanyName", "CompanyName", "nvarchar", 120, false, true, true, true, Array.Empty<string>()),
        new SchemaField("City", "City", "nvarchar", 80, true, false, true, true, Array.Empty<string>())
    }, "CustomerId");

    private static readonly SchemaObject Target = new("Account", new[]
    {
        new SchemaField("Name", "Name", "string", 255, false, true, true, true, Array.Empty<string>()),
        new SchemaField("SourceId__c", "SourceId__c", "string", 80, true, false, true, true, Array.Empty<string>(), IsExternalId: true),
        new SchemaField("BillingCity", "BillingCity", "string", 40, true, false, true, true, Array.Empty<string>())
    }, "SourceId__c");

    private static MappingRuleDraft Rule(string col, string target, TransformType type = TransformType.None) =>
        new(col, target, new TransformSpec(type), 0.95m, "test");

    private static MappingDraft Draft(IEnumerable<MappingRuleDraft> rules, params string[] unmapped) =>
        new("dbo.Customer", "Account", "SourceId__c", rules.ToList(), unmapped);

    private static MappingDraft V1() => Draft(
        new[] { Rule("CustomerId", "SourceId__c"), Rule("CompanyName", "Name", TransformType.Trim) }, "City");

    private static MappingDraft V2() => Draft(
        new[] { Rule("CustomerId", "SourceId__c"), Rule("CompanyName", "Name", TransformType.Trim), Rule("City", "BillingCity", TransformType.Truncate) });

    // No rule for the required Name field
    private static MappingDraft WithErrors() => Draft(
        new[] { Rule("CustomerId", "SourceId__c") }, "CompanyName", "City");

    // ---------- fakes ----------

    private sealed class FakeSourceReader : ISourceSchemaReader
    {
        public Task<SchemaObject> ReadAsync(string name, CancellationToken ct = default) => Task.FromResult(Source);
    }

    private sealed class FakeTargetReader : ISalesforceSchemaReader
    {
        public Task<SchemaObject> ReadAsync(string name, CancellationToken ct = default) => Task.FromResult(Target);
    }

    private sealed class FakeGenerator : IMappingGenerator
    {
        private readonly Queue<MappingDraft> _drafts;
        private readonly MappingValidator _validator = new();
        public List<MappingGenerationRequest> Requests { get; } = new();

        public FakeGenerator(params MappingDraft[] drafts) => _drafts = new Queue<MappingDraft>(drafts);

        public Task<MappingGenerationResult> GenerateAsync(MappingGenerationRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            var draft = _drafts.Dequeue();
            return Task.FromResult(new MappingGenerationResult(
                draft, _validator.Validate(draft, request.Source, request.Target), "fake-model", "test-prompt", 1));
        }
    }

    // Behaves like SqlMappingStore: next version number, one Approved version per table and object,
    // editing only while Draft or Validated.
    private sealed class InMemoryMappingStore : IMappingStore
    {
        private readonly Dictionary<Guid, StoredMapping> _items = new();
        private readonly List<PromptHistoryItem> _prompts = new();
        private long _nextRuleId = 1;

        public Task<StoredMapping> CreateVersionAsync(NewMappingVersion v, CancellationToken ct = default)
        {
            var d = v.Draft;
            var version = _items.Values
                .Where(m => m.Header.SourceTable == d.SourceTable && m.Header.TargetObject == d.TargetObject)
                .Select(m => m.Header.Version).DefaultIfEmpty(0).Max() + 1;

            var header = new MappingHeader(Guid.NewGuid(), d.SourceTable, d.TargetObject, d.ExternalIdField, version,
                MappingStatus.Draft, v.GeneratedBy, v.LlmModel, null, null, DateTime.UtcNow);

            var rules = d.Rules.Where(r => r.TargetField is not null)
                .Select(r => new StoredRule(_nextRuleId++, r, Domain.Mapping.ReviewStatus.Pending,
                    v.ChangedColumns?.Contains(r.SourceColumn) == true))
                .ToList();

            var unmapped = d.UnmappedColumns
                .Concat(d.Rules.Where(r => r.TargetField is null).Select(r => r.SourceColumn))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var stored = new StoredMapping(header, rules, unmapped);
            _items[header.MappingId] = stored;

            if (v.PromptKind is not null)
                _prompts.Add(new PromptHistoryItem(header.MappingId, version, v.PromptKind, v.Instruction, v.CreatedBy, DateTime.UtcNow, v.LlmModel));

            return Task.FromResult(stored);
        }

        public Task<StoredMapping?> GetAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_items.TryGetValue(id, out var m) ? m : null);

        public Task<IReadOnlyList<MappingHeader>> ListAsync(MappingFilter f, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MappingHeader>>(_items.Values.Select(m => m.Header)
                .Where(h => f.SourceTable is null || h.SourceTable == f.SourceTable)
                .Where(h => f.TargetObject is null || h.TargetObject == f.TargetObject)
                .Where(h => f.Status is null || h.Status == f.Status)
                .OrderByDescending(h => h.Version).ToList());

        public Task<IReadOnlyList<PromptHistoryItem>> GetPromptsAsync(Guid id, CancellationToken ct = default)
        {
            var me = _items[id].Header;
            return Task.FromResult<IReadOnlyList<PromptHistoryItem>>(_prompts
                .Where(p => _items[p.MappingId].Header.SourceTable == me.SourceTable && _items[p.MappingId].Header.TargetObject == me.TargetObject)
                .OrderBy(p => p.Version).ToList());
        }

        public Task<StoredMapping> UpdateRuleAsync(Guid id, long ruleId, RuleEdit edit, CancellationToken ct = default)
        {
            var m = Find(id);
            if (m.Header.Status is not (MappingStatus.Draft or MappingStatus.Validated))
                throw new MappingConflictException($"A {m.Header.Status} mapping cannot be changed.");

            var rule = m.Rules.FirstOrDefault(r => r.RuleId == ruleId)
                       ?? throw new MappingNotFoundException($"Rule {ruleId} was not found.");

            var updated = edit.Action switch
            {
                RuleAction.Accept => rule with { ReviewStatus = Domain.Mapping.ReviewStatus.Accepted },
                RuleAction.Reject => rule with { ReviewStatus = Domain.Mapping.ReviewStatus.Rejected },
                _ => rule with
                {
                    ReviewStatus = Domain.Mapping.ReviewStatus.Edited,
                    Rule = rule.Rule with
                    {
                        TargetField = edit.TargetField ?? rule.Rule.TargetField,
                        Transform = edit.Transform ?? rule.Rule.Transform
                    }
                }
            };

            var header = m.Header.Status == MappingStatus.Validated && edit.Action != RuleAction.Accept
                ? m.Header with { Status = MappingStatus.Draft }
                : m.Header;

            var result = m with { Header = header, Rules = m.Rules.Select(r => r.RuleId == ruleId ? updated : r).ToList() };
            _items[id] = result;
            return Task.FromResult(result);
        }

        public Task<bool> TrySetStatusAsync(Guid id, MappingStatus from, MappingStatus to, CancellationToken ct = default)
        {
            var m = Find(id);
            if (m.Header.Status != from) return Task.FromResult(false);
            _items[id] = m with { Header = m.Header with { Status = to } };
            return Task.FromResult(true);
        }

        public Task<StoredMapping> ApproveAsync(Guid id, string approvedBy, CancellationToken ct = default)
        {
            var m = Find(id);
            if (m.Header.Status != MappingStatus.Validated)
                throw new MappingConflictException($"Only a Validated mapping can be approved (this one is {m.Header.Status}).");

            var same = _items.Values.Where(x =>
                x.Header.SourceTable == m.Header.SourceTable && x.Header.TargetObject == m.Header.TargetObject).ToList();

            if (same.Any(x => x.Header.Status == MappingStatus.Approved && x.Header.Version > m.Header.Version))
                throw new MappingConflictException("A newer version of this mapping was approved first.");

            foreach (var old in same.Where(x => x.Header.Status == MappingStatus.Approved))
                _items[old.Header.MappingId] = old with { Header = old.Header with { Status = MappingStatus.Retired } };

            var approved = m with { Header = m.Header with { Status = MappingStatus.Approved, ApprovedBy = approvedBy, ApprovedAt = DateTime.UtcNow } };
            _items[id] = approved;
            return Task.FromResult(approved);
        }

        private StoredMapping Find(Guid id) =>
            _items.TryGetValue(id, out var m) ? m : throw new MappingNotFoundException($"Mapping {id} was not found.");
    }

    private static (MappingService Service, InMemoryMappingStore Store, FakeGenerator Generator) Create(params MappingDraft[] drafts)
    {
        var store = new InMemoryMappingStore();
        var generator = new FakeGenerator(drafts);
        var service = new MappingService(new FakeSourceReader(), new FakeTargetReader(), generator, new MappingValidator(), store);
        return (service, store, generator);
    }

    private static GenerateMappingCommand Generate(string? instruction = "first", string target = "Account") =>
        new("dbo.Customer", target, instruction, "tester", Guid.NewGuid());

    private static RefineMappingCommand Refine(Guid id, string instruction = "also map City") =>
        new(id, instruction, "tester", Guid.NewGuid());

    // ---------- generate and refine ----------

    [Fact]
    public async Task Generate_saves_a_draft_and_records_the_prompt()
    {
        var (service, _, _) = Create(V1());

        var result = await service.GenerateAsync(Generate("trim names"));
        var header = result.Mapping.Header;

        Assert.Equal(1, header.Version);
        Assert.Equal(MappingStatus.Draft, header.Status);
        Assert.Equal("LLM", header.GeneratedBy);
        Assert.Equal("fake-model", header.LlmModel);
        Assert.Equal(2, result.Mapping.Rules.Count);
        Assert.Equal(new[] { "City" }, result.Mapping.UnmappedColumns);
        Assert.True(result.Validation.IsValid);

        var prompt = Assert.Single(await service.GetPromptsAsync(header.MappingId));
        Assert.Equal("Generate", prompt.Kind);
        Assert.Equal("trim names", prompt.Instruction);
        Assert.Equal("tester", prompt.CreatedBy);
    }

    [Fact]
    public async Task Generate_only_accepts_account_or_contact()
    {
        var (service, _, generator) = Create(V1());

        await Assert.ThrowsAsync<ArgumentException>(() => service.GenerateAsync(Generate(target: "Opportunity")));
        Assert.Empty(generator.Requests);
    }

    [Fact]
    public async Task Refine_creates_the_next_version_and_marks_the_changed_rules()
    {
        var (service, store, generator) = Create(V1(), V2());
        var v1 = (await service.GenerateAsync(Generate())).Mapping;

        var refined = await service.RefineAsync(Refine(v1.Header.MappingId, "Also map City to BillingCity"));

        Assert.Equal(2, refined.Mapping.Header.Version);
        Assert.Equal(MappingStatus.Draft, refined.Mapping.Header.Status);

        var changed = Assert.Single(refined.ChangedRuleIds);
        Assert.Equal("City", refined.Mapping.Rules.Single(r => r.RuleId == changed).Rule.SourceColumn);

        // the refine request carried the current mapping and the new instruction
        var request = generator.Requests[1];
        Assert.NotNull(request.CurrentMapping);
        Assert.Equal("Also map City to BillingCity", request.Instruction);

        // version 1 is untouched
        Assert.Equal(MappingStatus.Draft, (await store.GetAsync(v1.Header.MappingId))!.Header.Status);

        var history = await service.GetPromptsAsync(refined.Mapping.Header.MappingId);
        Assert.Equal(new[] { "Generate", "Refine" }, history.Select(h => h.Kind));
    }

    [Fact]
    public async Task Refine_needs_an_instruction()
    {
        var (service, _, _) = Create(V1());
        var v1 = (await service.GenerateAsync(Generate())).Mapping;

        await Assert.ThrowsAsync<ArgumentException>(() => service.RefineAsync(Refine(v1.Header.MappingId, "  ")));
    }

    [Fact]
    public async Task Unknown_mapping_is_not_found()
    {
        var (service, _, _) = Create();

        await Assert.ThrowsAsync<MappingNotFoundException>(() => service.GetAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<MappingNotFoundException>(() => service.RefineAsync(Refine(Guid.NewGuid())));
    }

    // ---------- validate and edit ----------

    [Fact]
    public async Task Validate_moves_a_clean_draft_to_validated_and_an_edit_sends_it_back()
    {
        var (service, _, _) = Create(V1());
        var id = (await service.GenerateAsync(Generate())).Mapping.Header.MappingId;

        var validated = await service.ValidateAsync(id);
        Assert.Equal(MappingStatus.Validated, validated.Mapping.Header.Status);

        // accepting a rule changes nothing, so it stays Validated
        var ruleId = validated.Mapping.Rules.Single(r => r.Rule.SourceColumn == "CompanyName").RuleId;
        var accepted = await service.EditRuleAsync(id, ruleId, new RuleEdit(RuleAction.Accept));
        Assert.Equal(MappingStatus.Validated, accepted.Mapping.Header.Status);

        // editing it needs a new check
        var edited = await service.EditRuleAsync(id, ruleId, new RuleEdit(RuleAction.Edit, Transform: new TransformSpec(TransformType.Truncate)));
        Assert.Equal(MappingStatus.Draft, edited.Mapping.Header.Status);
        Assert.Equal(ReviewStatus.Edited, edited.Mapping.Rules.Single(r => r.RuleId == ruleId).ReviewStatus);
        Assert.Equal(TransformType.Truncate, edited.Mapping.Rules.Single(r => r.RuleId == ruleId).Rule.Transform.Type);
    }

    [Fact]
    public async Task Rejecting_the_rule_for_a_required_field_is_a_validation_error()
    {
        var (service, _, _) = Create(V1());
        var created = (await service.GenerateAsync(Generate())).Mapping;
        var nameRule = created.Rules.Single(r => r.Rule.TargetField == "Name");

        var result = await service.EditRuleAsync(created.Header.MappingId, nameRule.RuleId, new RuleEdit(RuleAction.Reject));

        Assert.False(result.Validation.IsValid);
        Assert.Contains(result.Validation.Issues, i => i.Code == "REQUIRED_FIELD_MISSING");
        Assert.Contains("CompanyName", result.Mapping.ToDraft().UnmappedColumns);
    }

    [Fact]
    public async Task Validate_keeps_a_mapping_with_errors_in_draft()
    {
        var (service, _, _) = Create(WithErrors());
        var id = (await service.GenerateAsync(Generate())).Mapping.Header.MappingId;

        var result = await service.ValidateAsync(id);

        Assert.False(result.Validation.IsValid);
        Assert.Equal(MappingStatus.Draft, result.Mapping.Header.Status);
    }

    // ---------- approve: Gate B ----------

    [Fact]
    public async Task Approve_with_validation_errors_is_a_conflict_and_changes_nothing()
    {
        var (service, store, _) = Create(WithErrors());
        var id = (await service.GenerateAsync(Generate())).Mapping.Header.MappingId;

        var ex = await Assert.ThrowsAsync<MappingConflictException>(() => service.ApproveAsync(id, "boss"));

        Assert.Contains("validation error", ex.Message);
        Assert.Equal(MappingStatus.Draft, (await store.GetAsync(id))!.Header.Status);
    }

    [Fact]
    public async Task Approve_marks_a_clean_mapping_approved()
    {
        var (service, _, _) = Create(V1());
        var id = (await service.GenerateAsync(Generate())).Mapping.Header.MappingId;

        var approved = await service.ApproveAsync(id, "boss");

        Assert.Equal(MappingStatus.Approved, approved.Mapping.Header.Status);
        Assert.Equal("boss", approved.Mapping.Header.ApprovedBy);
        Assert.NotNull(approved.Mapping.Header.ApprovedAt);

        // approving again is harmless
        var again = await service.ApproveAsync(id, "someone else");
        Assert.Equal("boss", again.Mapping.Header.ApprovedBy);
    }

    [Fact]
    public async Task Approving_a_newer_version_retires_the_older_approved_one()
    {
        var (service, store, _) = Create(V1(), V2());
        var v1 = (await service.GenerateAsync(Generate())).Mapping.Header.MappingId;
        await service.ApproveAsync(v1, "boss");

        var v2 = (await service.RefineAsync(Refine(v1))).Mapping.Header.MappingId;
        await service.ApproveAsync(v2, "boss");

        Assert.Equal(MappingStatus.Retired, (await store.GetAsync(v1))!.Header.Status);
        Assert.Equal(MappingStatus.Approved, (await store.GetAsync(v2))!.Header.Status);

        var approved = await store.ListAsync(new MappingFilter(Status: MappingStatus.Approved));
        Assert.Equal(v2, Assert.Single(approved).MappingId);

        // a retired version cannot come back
        await Assert.ThrowsAsync<MappingConflictException>(() => service.ApproveAsync(v1, "boss"));
    }

    [Fact]
    public async Task Approving_an_older_version_after_a_newer_one_was_approved_is_a_conflict()
    {
        var (service, store, _) = Create(V1(), V2());
        var v1 = (await service.GenerateAsync(Generate())).Mapping.Header.MappingId;
        var v2 = (await service.RefineAsync(Refine(v1))).Mapping.Header.MappingId;

        await service.ApproveAsync(v2, "boss");

        var ex = await Assert.ThrowsAsync<MappingConflictException>(() => service.ApproveAsync(v1, "boss"));
        Assert.Contains("newer version", ex.Message);
        Assert.Equal(MappingStatus.Approved, (await store.GetAsync(v2))!.Header.Status);
    }

    [Fact]
    public async Task An_approved_mapping_cannot_be_edited()
    {
        var (service, _, _) = Create(V1());
        var created = (await service.GenerateAsync(Generate())).Mapping;
        await service.ApproveAsync(created.Header.MappingId, "boss");

        await Assert.ThrowsAsync<MappingConflictException>(() =>
            service.EditRuleAsync(created.Header.MappingId, created.Rules[0].RuleId, new RuleEdit(RuleAction.Reject)));
    }

    // ---------- transform settings stored as JSON ----------

    [Fact]
    public void Transform_without_settings_is_stored_as_null()
    {
        Assert.Null(TransformConfig.ToJson(new TransformSpec(TransformType.Trim)));
        Assert.Equal(TransformType.Trim, TransformConfig.FromJson(TransformType.Trim, null).Type);
    }

    [Fact]
    public void Transform_settings_round_trip_through_json()
    {
        var original = new TransformSpec(
            TransformType.PicklistMap,
            new Dictionary<string, string> { ["A"] = "Customer", ["P"] = "Prospect" },
            Value: "x", Separator: " ");

        var json = TransformConfig.ToJson(original);
        Assert.NotNull(json);

        var back = TransformConfig.FromJson(TransformType.PicklistMap, json);
        Assert.Equal("Customer", back.Map!["A"]);
        Assert.Equal("Prospect", back.Map!["P"]);
        Assert.Equal("x", back.Value);
        Assert.Equal(" ", back.Separator);
    }
}
