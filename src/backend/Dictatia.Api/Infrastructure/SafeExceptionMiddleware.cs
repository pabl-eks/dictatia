namespace Dictatia.Api.Infrastructure;

public sealed class SafeExceptionMiddleware(RequestDelegate next, ILogger<SafeExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception exception) when (!context.Response.HasStarted)
        {
            logger.LogError(exception, "Unhandled request failure of type {ExceptionType}", exception.GetType().Name);
            await ProblemDetailsResponse.WriteAsync(
                context,
                StatusCodes.Status500InternalServerError,
                "Internal Server Error",
                "internal_error");
        }
    }
}
