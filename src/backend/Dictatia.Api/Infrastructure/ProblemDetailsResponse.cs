using System.Text.Json;

namespace Dictatia.Api.Infrastructure;

public static class ProblemDetailsResponse
{
    public static async Task WriteAsync(HttpContext context, int status, string title, string code,
        string? transcribedQueryText = null)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.StatusCode = status;
        context.Response.ContentType = "application/problem+json";
        var correlationId = context.TraceIdentifier;
        context.Response.Headers["X-Correlation-Id"] = correlationId;

        var problem = new Dictionary<string, object?>
        {
            ["type"] = "about:blank",
            ["title"] = title,
            ["status"] = status,
            ["code"] = code,
            ["correlationId"] = correlationId
        };
        if (!string.IsNullOrWhiteSpace(transcribedQueryText) && transcribedQueryText.Length <= 2_000)
            problem["transcribedQueryText"] = transcribedQueryText;

        await JsonSerializer.SerializeAsync(context.Response.Body, problem);
    }

    public static async Task WriteValidationAsync(HttpContext context, IDictionary<string, string[]> errors,
        string? transcribedQueryText = null)
    {
        if (context.Response.HasStarted) return;
        context.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        context.Response.ContentType = "application/problem+json";
        var correlationId = context.TraceIdentifier;
        context.Response.Headers["X-Correlation-Id"] = correlationId;
        var problem = new Dictionary<string, object?>
        {
            ["type"] = "about:blank",
            ["title"] = "Validation Failed",
            ["status"] = StatusCodes.Status422UnprocessableEntity,
            ["code"] = "validation_error",
            ["correlationId"] = correlationId,
            ["errors"] = errors
        };
        if (!string.IsNullOrWhiteSpace(transcribedQueryText) && transcribedQueryText.Length <= 2_000)
            problem["transcribedQueryText"] = transcribedQueryText;
        await JsonSerializer.SerializeAsync(context.Response.Body, problem);
    }
}
