using Dictatia.Api.DemoData.Application;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;

namespace Dictatia.Api.DemoData.Api;

public sealed record DemoDataSeedResponse(
    string Version,
    int GroupCount,
    int CustomerCount,
    int ContactCount,
    int ActivityCount,
    int CommitmentCount,
    IReadOnlyDictionary<string, int> ActivitiesByType,
    DateTime SeededAtUtc,
    bool Replayed);

public static class DemoDataEndpoints
{
    private const string RateLimitOperation = "demo-data-seed";

    public static IEndpointRouteBuilder MapDemoDataEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/api/v1/admin/demo-data")
            .RequireAuthorization()
            .WithTags("DemoData")
            .MapPost("/seed", SeedAsync)
            .WithName("seedDemoData")
            .Produces<DemoDataSeedResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return endpoints;
    }

    private static async Task<IResult> SeedAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authentication,
        AuthRateLimiter rateLimiter,
        DemoDataSeedService seedService,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (context.User.IsIntegrationPrincipal())
            return await ProblemAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
        if (!ActiveMembershipService.TryGetUserId(context.User, out var userId))
            return await ProblemAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");

        var identity = await authentication.GetActiveIdentityAsync(context.User, cancellationToken);
        if (identity is null)
            return await ProblemAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
        if (identity.Role != WorkspaceRole.ADMIN)
            return await ProblemAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");

        var rateDecision = rateLimiter.TryConsumeAdministrative(
            RateLimitOperation,
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            userId.ToString("D"));
        if (!rateDecision.Allowed)
        {
            context.Response.Headers.RetryAfter = rateDecision.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return await ProblemAsync(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited");
        }

        var idempotencyKey = context.Request.Headers["Idempotency-Key"].ToString();
        if (idempotencyKey.Length is < 16 or > 128 || idempotencyKey.Any(char.IsControl))
            return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");

        var outcome = await seedService.SeedAsync(userId, idempotencyKey, cancellationToken);
        if (outcome.Result is { } result)
            return Results.Ok(new DemoDataSeedResponse(result.Version, result.GroupCount, result.CustomerCount,
                result.ContactCount, result.ActivityCount, result.CommitmentCount, result.ActivitiesByType,
                result.SeededAtUtc, result.Replayed));

        var code = outcome.ConflictCode ?? "demo_data_conflict";
        return await ProblemAsync(context, StatusCodes.Status409Conflict, "Demo Data Conflict", code);
    }

    private static async Task<bool> ValidateCsrfAsync(HttpContext context, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(context);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden,
                "CSRF Validation Failed", "csrf_validation_failed");
            return false;
        }
    }

    private static async Task<IResult> ProblemAsync(HttpContext context, int status, string title, string code)
    {
        await ProblemDetailsResponse.WriteAsync(context, status, title, code);
        return Results.Empty;
    }
}
