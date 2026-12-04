using CrmSync.Api.Contracts;
using CrmSync.Application.Abstractions;
using CrmSync.Infrastructure.Sql;
using Microsoft.Extensions.Options;

namespace CrmSync.Api.Endpoints;

public static class SchemaEndpoints
{
    // MVP scope (design document, section 1): Account and Contact only.
    private static readonly string[] TargetObjects = { "Account", "Contact" };

    public static IEndpointRouteBuilder MapSchemaEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health", () => Results.Ok(new { status = "ok", time = DateTime.UtcNow }))
            .WithTags("System")
            .WithSummary("Is the API running?");

        // GET /sources: what the UI can offer in its pickers.
        app.MapGet("/sources", (IOptions<SyncOptions> sync) =>
            Results.Ok(new SourcesResponse(sync.Value.AllowedSourceTables, TargetObjects)))
            .WithTags("Schema")
            .WithSummary("Allowed source tables and target objects");

        // GET /schema/source/dbo.Customer
        app.MapGet("/schema/source/{table}", async (string table, ISourceSchemaReader reader, CancellationToken ct) =>
            Results.Ok(await reader.ReadAsync(table, ct)))
            .WithTags("Schema")
            .WithSummary("Columns of an allowed SQL Server table");

        // GET /schema/salesforce/Account
        app.MapGet("/schema/salesforce/{objectName}", async (string objectName, ISalesforceSchemaReader reader, CancellationToken ct) =>
        {
            var name = TargetObjects.FirstOrDefault(t => string.Equals(t, objectName, StringComparison.OrdinalIgnoreCase))
                       ?? throw new ArgumentException("Target object must be Account or Contact.");
            return Results.Ok(await reader.ReadAsync(name, ct));
        })
        .WithTags("Schema")
        .WithSummary("Fields of a Salesforce object (Describe API)");

        return app;
    }
}
