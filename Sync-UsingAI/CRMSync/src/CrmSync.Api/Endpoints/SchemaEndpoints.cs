using CrmSync.Api.Contracts;
using System.Diagnostics;
using CrmSync.Application.Abstractions;
using CrmSync.Infrastructure.Sql;
using Microsoft.Data.SqlClient;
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

        // GET /health/db: opens a real connection with SourceDb:ConnectionString and counts the tables in the sync schema.
        app.MapGet("/health/db", async (IOptions<SourceDbOptions> db, IHostEnvironment env, CancellationToken ct) =>
        {
            var watch = Stopwatch.StartNew();
            try
            {
                await using var connection = new SqlConnection(db.Value.ConnectionString);
                await connection.OpenAsync(ct);

                await using var command = new SqlCommand(
                    "SELECT DB_NAME(), @@SERVERNAME, " +
                    "(SELECT COUNT(*) FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE s.name = 'sync');",
                    connection);
                await using var reader = await command.ExecuteReaderAsync(ct);
                await reader.ReadAsync(ct);

                var syncTables = reader.GetInt32(2);
                return Results.Ok(new
                {
                    status = syncTables >= 9 ? "ok" : "connected-but-sync-tables-missing",
                    database = reader.GetString(0),
                    server = reader.GetString(1),
                    syncTables,
                    expectedSyncTables = 9,
                    elapsedMs = watch.ElapsedMilliseconds
                });
            }
            catch (SqlException ex)
            {
                // The reason is shown only in Development; elsewhere it is only in the log.
                return Results.Json(new
                {
                    status = "database-unreachable",
                    error = env.IsDevelopment() ? ex.Message : "The database could not be reached. See the log.",
                    elapsedMs = watch.ElapsedMilliseconds
                }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
        .WithTags("System")
        .WithSummary("Can the API reach SQL Server? Counts the sync tables");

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