using CrmSync.Api.Contracts;
using CrmSync.Api.Infrastructure;
using CrmSync.Application.Abstractions;
using CrmSync.Application.Mapping;
using CrmSync.Domain.Mapping;

namespace CrmSync.Api.Endpoints;

public static class MappingEndpoints
{
    public static IEndpointRouteBuilder MapMappingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/mappings").WithTags("Mappings");

        // GET /mappings?sourceTable=dbo.Customer&targetObject=Account&status=Approved&page=1&pageSize=50
        group.MapGet("/", async (
            IMappingService service,
            string? sourceTable,
            string? targetObject,
            MappingStatus? status,
            int? page,
            int? pageSize,
            CancellationToken ct) =>
        {
            var filter = new MappingFilter(sourceTable, targetObject, status,
                Math.Max(page ?? 1, 1), Math.Clamp(pageSize ?? 50, 1, 200));
            return Results.Ok(await service.ListAsync(filter, ct));
        })
        .WithSummary("List mapping versions");

        // POST /mappings/generate: the LLM proposes a mapping. This can take a while on a slow model.
        group.MapPost("/generate", async (
            GenerateMappingRequest body, IMappingService service, HttpContext http, CancellationToken ct) =>
        {
            var result = await service.GenerateAsync(new GenerateMappingCommand(
                body.SourceTable, body.TargetObject, body.Instruction,
                RequestContext.User(http), RequestContext.CorrelationId(http)), ct);

            var response = MappingResponse.From(result);
            return Results.Created($"/mappings/{response.Header.MappingId}", response);
        })
        .WithSummary("Generate a draft mapping with the LLM");

        group.MapGet("/{id:guid}", async (Guid id, IMappingService service, CancellationToken ct) =>
            Results.Ok(MappingResponse.From(await service.GetAsync(id, ct))))
        .WithSummary("Get a mapping with a fresh validation against the live schemas");

        // POST /mappings/{id}/refine: "map Phone to Account.Phone instead" creates the next version as a new Draft.
        group.MapPost("/{id:guid}/refine", async (
            Guid id, RefineMappingRequest body, IMappingService service, HttpContext http, CancellationToken ct) =>
        {
            var result = await service.RefineAsync(new RefineMappingCommand(
                id, body.Instruction, RequestContext.User(http), RequestContext.CorrelationId(http)), ct);

            var response = MappingResponse.From(result);
            return Results.Created($"/mappings/{response.Header.MappingId}", response);
        })
        .WithSummary("Refine a mapping with a new instruction (creates a new version)");

        // PATCH /mappings/{id}/rules/{ruleId}: accept, edit or reject one rule.
        group.MapPatch("/{id:guid}/rules/{ruleId:long}", async (
            Guid id, long ruleId, RuleEditRequest body, IMappingService service, CancellationToken ct) =>
        {
            var result = await service.EditRuleAsync(id, ruleId, new RuleEdit(body.Action, body.TargetField, body.Transform), ct);
            return Results.Ok(MappingResponse.From(result));
        })
        .WithSummary("Accept, edit or reject one rule");

        group.MapPost("/{id:guid}/validate", async (Guid id, IMappingService service, CancellationToken ct) =>
            Results.Ok(MappingResponse.From(await service.ValidateAsync(id, ct))))
        .WithSummary("Validate the mapping (Draft becomes Validated when there are no errors)");

        // Approval is the human gate: 409 if validation errors remain or a newer version is already approved.
        group.MapPost("/{id:guid}/approve", async (
            Guid id, IMappingService service, HttpContext http, CancellationToken ct) =>
            Results.Ok(MappingResponse.From(await service.ApproveAsync(id, RequestContext.User(http), ct))))
        .WithSummary("Approve the mapping");

        group.MapGet("/{id:guid}/prompts", async (Guid id, IMappingService service, CancellationToken ct) =>
            Results.Ok(await service.GetPromptsAsync(id, ct)))
        .WithSummary("Prompt history across all versions of this mapping");

        return app;
    }
}
