using System.Text.Json;
using System.Text.Json.Serialization;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Activities.Api;

public static class ActivitySummaryEndpoints
{
    private const int MaxBodyBytes = 262_144;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    public static IEndpointRouteBuilder MapActivitySummaryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/v1/ai/activity-summary", Generate)
            .WithName("generateActivitySummary")
            .WithTags("Activities")
            .RequireAuthorization()
            .Accepts<GenerateActivitySummaryRequest>("application/json")
            .Produces<ActivitySummaryProposal>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status504GatewayTimeout);
        endpoints.MapGet("/api/v1/ai/activity-summary/capability", GetCapability)
            .WithName("getActivitySummaryCapability")
            .WithTags("Activities")
            .RequireAuthorization()
            .Produces<ActivitySummaryCapability>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return endpoints;
    }

    private static async Task<IResult> GetCapability(
        HttpContext context,
        AuthenticationService authentication,
        IOptions<ActivitySummaryOptions> options,
        CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, cancellationToken);
        if (actor is null) return Results.Empty;
        return Results.Json(new ActivitySummaryCapability(options.Value.Enabled), JsonOptions);
    }

    private static async Task<IResult> Generate(
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authentication,
        AuthRateLimiter rateLimiter,
        IOptions<ActivitySummaryOptions> options,
        ActivitySummaryService service,
        CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, cancellationToken);
        if (actor is null) return Results.Empty;

        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery))
            return Results.Empty;

        var rateDecision = rateLimiter.TryConsumeActivitySummary(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            actor.IdentityKey,
            options.Value.RateLimitPerIp,
            options.Value.RateLimitPerIdentity,
            TimeSpan.FromSeconds(options.Value.RateLimitWindowSeconds));
        if (!rateDecision.Allowed)
        {
            context.Response.Headers.RetryAfter = rateDecision.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return await Problem(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited");
        }

        var body = await ReadBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;

        if (!TryParseRequest(body, out var request, out var parseErrors, out var invalidJson))
        {
            if (invalidJson)
                return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");
            return await Validation(context, parseErrors!);
        }

        ActivitySummaryGenerationResult result;
        try
        {
            result = await service.GenerateAsync(
                new ActivitySummaryInput(request!.Notes!, request.ActivityType, request.Length ?? ActivitySummaryLength.MEDIUM),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A disconnected client must not be converted into an internal error.
            return Results.Empty;
        }

        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        return result.Failure switch
        {
            ActivitySummaryFailure.None => Results.Json(new ActivitySummaryProposal(result.Summary!), JsonOptions),
            ActivitySummaryFailure.Disabled or ActivitySummaryFailure.Unavailable =>
                await Problem(context, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", "activity_ai_unavailable"),
            ActivitySummaryFailure.Timeout =>
                await Problem(context, StatusCodes.Status504GatewayTimeout, "Gateway Timeout", "activity_ai_timeout"),
            ActivitySummaryFailure.InvalidProviderResponse or ActivitySummaryFailure.ProviderFailure =>
                await Problem(context, StatusCodes.Status502BadGateway, "Bad Gateway", "activity_ai_invalid_response"),
            _ => await Problem(context, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", "activity_ai_unavailable")
        };
    }

    private static bool TryParseRequest(
        byte[] body,
        out GenerateActivitySummaryRequest? request,
        out Dictionary<string, string[]>? errors,
        out bool invalidJson)
    {
        request = null;
        errors = null;
        invalidJson = false;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            invalidJson = true;
            return false;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                invalidJson = true;
                return false;
            }

            var parseErrors = new Dictionary<string, string[]>(StringComparer.Ordinal);
            if (document.RootElement.TryGetProperty("notes", out var notes) && notes.ValueKind != JsonValueKind.String)
                parseErrors["notes"] = ["notes must be a string."];
            if (document.RootElement.TryGetProperty("activityType", out var activityType) &&
                (activityType.ValueKind != JsonValueKind.String ||
                 !Enum.TryParse<ActivityType>(activityType.GetString(), ignoreCase: false, out var parsedType) ||
                 !Enum.IsDefined(parsedType)))
                parseErrors["activityType"] = ["activityType must be VISIT, CALL, EMAIL, MEETING or MESSAGE."];
            if (document.RootElement.TryGetProperty("length", out var length) &&
                (length.ValueKind != JsonValueKind.String ||
                 !Enum.TryParse<ActivitySummaryLength>(length.GetString(), ignoreCase: false, out var parsedLength) ||
                 !Enum.IsDefined(parsedLength)))
                parseErrors["length"] = ["length must be SHORT, MEDIUM or LONG."];

            if (parseErrors.Count > 0)
            {
                errors = parseErrors;
                return false;
            }

            try
            {
                request = document.RootElement.Deserialize<GenerateActivitySummaryRequest>(JsonOptions);
            }
            catch (JsonException)
            {
                invalidJson = true;
                return false;
            }

            if (request is null)
            {
                invalidJson = true;
                return false;
            }

            return true;
        }
    }

    private static async Task<SummaryActor?> AuthorizeAsync(
        HttpContext context,
        AuthenticationService authentication,
        CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            if (!context.User.HasIntegrationPermission(IntegrationPermissions.ActivitiesWrite) ||
                !context.User.TryGetIntegrationId(out var integrationId))
            {
                await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
                return null;
            }

            return new SummaryActor("integration", $"integration:{integrationId:D}");
        }

        if (await authentication.GetActiveIdentityAsync(context.User, cancellationToken) is not { } identity)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
            return null;
        }

        return new SummaryActor("user", $"user:{identity.User.Id:D}");
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength > MaxBodyBytes)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large");
            return null;
        }

        await using var stream = new MemoryStream();
        var buffer = new byte[8192];
        var total = 0;
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > MaxBodyBytes)
            {
                await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large");
                return null;
            }

            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        return stream.ToArray();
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
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "CSRF Validation Failed", "csrf_validation_failed");
            return false;
        }
    }

    private static async Task<IResult> Validation(HttpContext context, Dictionary<string, string[]> errors)
    {
        await ProblemDetailsResponse.WriteValidationAsync(context, errors);
        return Results.Empty;
    }

    private static async Task<IResult> Problem(HttpContext context, int status, string title, string code)
    {
        await ProblemDetailsResponse.WriteAsync(context, status, title, code);
        return Results.Empty;
    }

    private sealed record SummaryActor(string Kind, string IdentityKey);
}
