using CrmSync.Application.Abstractions;
using CrmSync.Application.Mapping;
using CrmSync.Infrastructure.Salesforce;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace CrmSync.Api.Infrastructure;

/// <summary>
/// Turns exceptions from the application layer into RFC 7807 problem details.
/// The correlation ID is added to every problem response in Program.cs (CustomizeProblemDetails).
/// Messages of unexpected errors are never sent to the caller; they are only logged.
/// </summary>
public sealed class ApiExceptionHandler : IExceptionHandler
{
    private readonly IProblemDetailsService _problems;
    private readonly ILogger<ApiExceptionHandler> _logger;

    public ApiExceptionHandler(IProblemDetailsService problems, ILogger<ApiExceptionHandler> logger)
    {
        _problems = problems;
        _logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception ex, CancellationToken ct)
    {
        // The caller closed the connection (for example a browser gave up waiting for the model). Nobody is left to answer.
        if (ex is OperationCanceledException && http.RequestAborted.IsCancellationRequested)
            return true;

        var problem = Map(ex);

        if (problem.Status >= 500)
            _logger.LogError(ex, "Request failed with {Status}: {Title}", problem.Status, problem.Title);
        else
            _logger.LogWarning("Request rejected with {Status}: {Title} - {Detail}", problem.Status, problem.Title, problem.Detail);

        http.Response.StatusCode = problem.Status!.Value;
        return await _problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = problem,
            Exception = ex
        });
    }

    private static ProblemDetails Map(Exception ex) => ex switch
    {
        PromptRejectedException e => Make(400, "The instruction was rejected", e.Reason),
        ArgumentException e => Make(400, "The request is not valid", e.Message),
        MappingNotFoundException e => Make(404, "Not found", e.Message),
        MappingConflictException e => Make(409, "Conflict", e.Message),
        MappingGenerationException e => Make(422, "The model did not return a usable mapping", e.Message),

        LlmUnavailableException { IsTimeout: true } e => Make(504, "The model took too long to answer", e.Message),
        LlmUnavailableException e => Make(503, "The model is not available", e.Message),

        SalesforceApiException { StatusCode: System.Net.HttpStatusCode.NotFound } =>
            Make(404, "Salesforce object not found", "Salesforce does not know that object."),
        SalesforceApiException => Make(502, "Salesforce returned an error", "Salesforce did not accept the request. Quote the correlation ID to support."),

        // The SQL schema reader reports an unknown or not allowed table this way.
        InvalidOperationException e when e.Message.StartsWith("Table '", StringComparison.Ordinal) =>
            e.Message.Contains("is not in Sync:AllowedSourceTables", StringComparison.Ordinal)
                ? Make(400, "Table not allowed", e.Message)
                : Make(404, "Table not found", e.Message),

        SqlException => Make(503, "The database is not available", "The database could not be reached. Quote the correlation ID to support."),

        _ => Make(500, "Unexpected error", "Something went wrong. Quote the correlation ID to support.")
    };

    private static ProblemDetails Make(int status, string title, string detail) =>
        new() { Status = status, Title = title, Detail = detail };
}
