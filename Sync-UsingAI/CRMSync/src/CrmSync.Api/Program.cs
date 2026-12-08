using System.Text.Json.Serialization;
using CrmSync.Api.Endpoints;
using CrmSync.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Enums travel as text ("Approved", "PicklistMap"), not numbers.
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Every error is a problem-details body that carries the correlation ID.
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
    ctx.ProblemDetails.Extensions["correlationId"] = RequestContext.CorrelationId(ctx.HttpContext).ToString());
builder.Services.AddExceptionHandler<ApiExceptionHandler>();

builder.Services.AddOpenApi();
builder.Services.AddCrmSync(builder.Configuration);

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages(); // 404 / 405 also come back as problem details

if (app.Environment.IsDevelopment())
    app.MapOpenApi(); // the OpenAPI document is at /openapi/v1.json

app.MapSchemaEndpoints();
app.MapMappingEndpoints();
app.MapSyncEndpoints();

app.Run();

public partial class Program { }
