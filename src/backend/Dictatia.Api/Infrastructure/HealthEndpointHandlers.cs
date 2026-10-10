using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Dictatia.Api.Infrastructure;

public static class HealthEndpointHandlers
{
    public static IResult GetLiveness() => TypedResults.Ok(new HealthResponse("Healthy"));

    public static async Task<IResult> GetReadiness(
        HealthCheckService healthCheckService,
        CancellationToken cancellationToken)
    {
        var report = await healthCheckService.CheckHealthAsync(
            check => check.Tags.Contains("ready"),
            cancellationToken);
        var response = new HealthResponse(report.Status == HealthStatus.Healthy ? "Healthy" : "Unhealthy");

        return report.Status == HealthStatus.Healthy
            ? TypedResults.Ok(response)
            : TypedResults.Json(response, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}

public sealed record HealthResponse(string Status);
