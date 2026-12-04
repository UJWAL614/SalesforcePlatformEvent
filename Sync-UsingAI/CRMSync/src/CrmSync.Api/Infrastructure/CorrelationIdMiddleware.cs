namespace CrmSync.Api.Infrastructure;

/// <summary>
/// Gives every request a correlation ID: the caller's X-Correlation-Id if it is a GUID, otherwise a new one.
/// It goes back in the response header, into the log scope, and from there into LlmCallLog and error responses.
/// </summary>
public sealed class CorrelationIdMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<CorrelationIdMiddleware> _logger;

    public CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var id = Guid.TryParse(context.Request.Headers[RequestContext.CorrelationHeader].FirstOrDefault(), out var given)
            ? given
            : Guid.NewGuid();

        context.Items[RequestContext.CorrelationItemKey] = id;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[RequestContext.CorrelationHeader] = id.ToString();
            return Task.CompletedTask;
        });

        using (_logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
        {
            await _next(context);
        }
    }
}
