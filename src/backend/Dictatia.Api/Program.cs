using Dictatia.Api.Infrastructure;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi("v1", options =>
{
    options.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_1;
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info.Title = "Dictatia API";
        document.Info.Version = "1.0.0";
        return Task.CompletedTask;
    });
});
builder.Services.AddHealthChecks()
    .AddCheck<PostgresHealthCheck>("postgres", tags: ["ready"]);
builder.Services.AddDictatiaIdentity(builder.Configuration, builder.Environment);

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.IncludeScopes = true;
    options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffzzz ";
});

var app = builder.Build();

if (builder.Configuration.GetValue("Database:ApplyMigrations", true))
{
    await using var migrationScope = app.Services.CreateAsyncScope();
    await migrationScope.ServiceProvider.GetRequiredService<DatabaseMigrationRunner>()
        .ApplyAsync(CancellationToken.None);
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<SafeExceptionMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.UseStatusCodePages(async statusContext =>
{
    var context = statusContext.HttpContext;
    if (context.Response.StatusCode < StatusCodes.Status400BadRequest ||
        context.Response.HasStarted ||
        context.Response.ContentLength is not null)
    {
        return;
    }

    var title = context.Response.StatusCode == StatusCodes.Status404NotFound
        ? "Resource Not Found"
        : "Request Failed";
    await ProblemDetailsResponse.WriteAsync(context, context.Response.StatusCode, title, "http_error");
});

app.MapOpenApi("/openapi/{documentName}.json");
app.MapGet("/health/live", HealthEndpointHandlers.GetLiveness)
    .WithName("getLiveness")
    .WithTags("Operations")
    .Produces<HealthResponse>(StatusCodes.Status200OK)
    .ProducesProblem(StatusCodes.Status404NotFound);
app.MapGet("/health/ready", HealthEndpointHandlers.GetReadiness)
    .WithName("getReadiness")
    .WithTags("Operations")
    .Produces<HealthResponse>(StatusCodes.Status200OK)
    .Produces<HealthResponse>(StatusCodes.Status503ServiceUnavailable)
    .ProducesProblem(StatusCodes.Status404NotFound);
app.MapIdentityEndpoints();
app.MapInvitationEndpoints();

if (app.Environment.IsEnvironment("Testing"))
{
    // This route exists only in the test host so the global error contract is
    // exercised without exposing a diagnostic endpoint in a real deployment.
    app.MapGet("/__test__/throw", (HttpContext _) => throw new InvalidOperationException("test-internal-detail"));
}

app.Run();

public partial class Program
{
}
