using CrmSync.Api.Contracts;
using CrmSync.Api.Infrastructure;
using CrmSync.Application.Abstractions;
using CrmSync.Application.Sync;
using CrmSync.Infrastructure.Salesforce;

namespace CrmSync.Api.Endpoints;

public static class SyncEndpoints
{
    public static IEndpointRouteBuilder MapSyncEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/sync").WithTags("Sync");

        // POST /sync/push/preview: the first rows (at most 10) as Salesforce would receive them. Nothing is written.
        group.MapPost("/push/preview", async (
            PushPreviewRequest body, IPushService service, HttpContext http, CancellationToken ct) =>
        {
            var f = body.Filter;
            var filter = f is null
                ? PushFilter.None
                : new PushFilter(f.IsActive, f.KeyFrom, f.KeyTo, PushFilter.ParseRowVersion(f.ChangedSince));

            var preview = await service.PreviewAsync(new PushPreviewCommand(
                body.MappingId, filter, body.Limit ?? PushService.MaxPreviewRows,
                RequestContext.User(http), RequestContext.CorrelationId(http)), ct);

            return Results.Ok(PushPreviewResponse.From(preview));
        })
        .WithSummary("Preview the payloads a push would send (no write)");

        // POST /sync/push: starts a DryRun, Incremental or Full push and answers 202 at once. Poll GET /sync/runs/{id}.
        group.MapPost("/push", async (
            PushRunRequest body, IPushRunService service, HttpContext http, CancellationToken ct) =>
        {
            var f = body.Filter;
            var filter = f is null
                ? PushFilter.None
                : new PushFilter(f.IsActive, f.KeyFrom, f.KeyTo, PushFilter.ParseRowVersion(f.ChangedSince));

            var runId = await service.StartAsync(new PushRunCommand(
                body.MappingId, body.Mode, filter,
                RequestContext.User(http), RequestContext.CorrelationId(http)), ct);

            return Results.Accepted($"/sync/runs/{runId}", new PushRunStarted(runId, "Running"));
        })
        .WithSummary("Start a push (DryRun, Incremental or Full)");

        // GET /sync/runs?direction=Push&status=Failed&page=1&pageSize=50
        group.MapGet("/runs", async (
            IPushRunService service, string? direction, string? status, int? page, int? pageSize, CancellationToken ct) =>
        {
            var runs = await service.ListRunsAsync(
                new RunFilter(direction, status, page ?? 1, pageSize ?? 50), ct);
            return Results.Ok(runs.Select(SyncRunResponse.From));
        })
        .WithSummary("List runs, newest first");

        // GET /sync/runs/{id}: counters while it runs, and the first 200 errors.
        group.MapGet("/runs/{id:guid}", async (Guid id, IPushRunService service, CancellationToken ct) =>
            Results.Ok(RunDetailsResponse.From(await service.GetRunAsync(id, ct))))
        .WithSummary("Run status, counters and errors");

        // GET /health/limits: the last Sforce-Limit-Info header seen (no extra API call).
        app.MapGet("/health/limits", (SalesforceApiUsage usage) =>
            usage.Latest is { } u
                ? Results.Ok(new { available = true, used = u.Used, limit = u.Limit, percent = u.Percent, readAtUtc = u.ReadAtUtc })
                : Results.Ok(new { available = false, used = 0, limit = 0, percent = 0.0, readAtUtc = (DateTime?)null }))
            .WithTags("System")
            .WithSummary("Salesforce API usage from the last response header");

        return app;
    }
}
