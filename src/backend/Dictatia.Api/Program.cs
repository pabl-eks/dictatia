using Dictatia.Api.Infrastructure;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Customers.Api;
using Microsoft.OpenApi;
using Microsoft.AspNetCore.HttpOverrides;
using System.Net;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi("v1", options =>
{
    options.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_1;
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info.Title = "Dictatia API";
        document.Info.Version = "1.0.0";
        var components = document.Components ??= new OpenApiComponents();
        components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        components.SecuritySchemes["cookieAuth"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Cookie,
            Name = "dictatia.session"
        };
        components.SecuritySchemes["bearerAuth"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "dtia_<key-id>.<secret>"
        };

        foreach (var (path, pathItem) in document.Paths)
        {
            if (pathItem is null)
            {
                continue;
            }

            var operations = pathItem.Operations;
            if (operations is null)
            {
                continue;
            }

            foreach (var operation in operations.Values)
            {
                var customerOrReference = path.StartsWith("/api/v1/customers", StringComparison.Ordinal) ||
                                           path.StartsWith("/api/v1/commercial-groups", StringComparison.Ordinal) ||
                                           path == "/api/v1/reference/countries";
                var customerDelete = path == "/api/v1/customers/{customerId}" && operation.OperationId == "deleteCustomer";
                var scheme = customerDelete
                    ? "cookieAuth"
                    : customerOrReference
                    ? null
                    : path == "/api/v1/integrations/self"
                    ? "bearerAuth"
                    : path.StartsWith("/api/v1/admin/", StringComparison.Ordinal) ||
                      path is "/api/v1/auth/me" or "/api/v1/auth/logout" or "/api/v1/auth/password/change"
                        ? "cookieAuth"
                        : null;
                if (scheme is null)
                {
                    if (customerOrReference)
                    {
                        operation.Security =
                        [
                            new OpenApiSecurityRequirement
                            {
                                [new OpenApiSecuritySchemeReference("cookieAuth", document, null)] = []
                            },
                            new OpenApiSecurityRequirement
                            {
                                [new OpenApiSecuritySchemeReference("bearerAuth", document, null)] = []
                            }
                        ];
                    }
                    continue;
                }

                operation.Security =
                [
                    new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecuritySchemeReference(scheme, document, null)] = []
                    }
                ];
            }
        }

        return Task.CompletedTask;
    });
});
builder.Services.AddHealthChecks()
    .AddCheck<PostgresHealthCheck>("postgres", tags: ["ready"]);
builder.Services.AddDictatiaIdentity(builder.Configuration, builder.Environment);
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    // Forwarded headers are ignored by default. They become effective only
    // when the deployment explicitly lists the proxy IPs or CIDR networks
    // that are allowed to send them.
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownProxies.Clear();
    options.KnownIPNetworks.Clear();

    foreach (var value in builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").GetChildren()
                 .Select(child => child.Value!)
                 .Where(value => !string.IsNullOrWhiteSpace(value)))
    {
        if (!IPAddress.TryParse(value, out var address))
        {
            throw new InvalidOperationException($"ForwardedHeaders:KnownProxies contains an invalid IP address: {value}");
        }

        options.KnownProxies.Add(address);
    }

    foreach (var value in builder.Configuration.GetSection("ForwardedHeaders:KnownNetworks").GetChildren()
                 .Select(child => child.Value!)
                 .Where(value => !string.IsNullOrWhiteSpace(value)))
    {
        try
        {
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(value));
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException($"ForwardedHeaders:KnownNetworks contains an invalid CIDR network: {value}", exception);
        }
    }
});

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.IncludeScopes = true;
    options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffzzz ";
});

var app = builder.Build();
var hasExplicitForwardedHeaderTrust =
    app.Configuration.GetSection("ForwardedHeaders:KnownProxies").GetChildren()
        .Any(child => !string.IsNullOrWhiteSpace(child.Value)) ||
    app.Configuration.GetSection("ForwardedHeaders:KnownNetworks").GetChildren()
        .Any(child => !string.IsNullOrWhiteSpace(child.Value));

if (builder.Configuration.GetValue("Database:ApplyMigrations", true))
{
    await using var migrationScope = app.Services.CreateAsyncScope();
    await migrationScope.ServiceProvider.GetRequiredService<DatabaseMigrationRunner>()
        .ApplyAsync(CancellationToken.None);
}

if (!hasExplicitForwardedHeaderTrust)
{
    // ASP.NET Core treats empty KnownProxies/KnownIPNetworks as unrestricted.
    // Strip forwarded identity headers until an operator explicitly configures
    // the proxy addresses or CIDR networks allowed to send them.
    app.Use(async (context, next) =>
    {
        context.Request.Headers.Remove("X-Forwarded-For");
        context.Request.Headers.Remove("X-Forwarded-Proto");
        await next();
    });
}

app.UseForwardedHeaders();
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
app.MapIntegrationEndpoints();
app.MapCustomerEndpoints();
app.MapCommercialGroupEndpoints();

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
