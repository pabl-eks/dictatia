using System.Text.Json;

namespace Dictatia.Api.Infrastructure;

public static class ProblemDetailsResponse
{
    public static async Task WriteAsync(HttpContext context, int status, string title, string code)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.StatusCode = status;
        context.Response.ContentType = "application/problem+json";
        var correlationId = context.TraceIdentifier;
        context.Response.Headers["X-Correlation-Id"] = correlationId;

        await JsonSerializer.SerializeAsync(
            context.Response.Body,
            new
            {
                type = "about:blank",
                title,
                status,
                code,
                correlationId
            });
    }
}
