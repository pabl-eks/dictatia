using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dictatia.Api.AIProcessing.Application;
using Dictatia.Api.AIProcessing.Domain;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;

namespace Dictatia.Api.AIProcessing.Api;

public sealed record AiJobCreateRequest(Guid PrivateNoteId, Guid[]? ClipIds);
public sealed record AiJobRetryRequest(long ExpectedExecutionNumber);
public sealed record AiJobResponse(
    Guid Id,
    Guid PrivateNoteId,
    Guid[] SourceClipIds,
    string Status,
    long ExecutionNumber,
    int AutomaticAttemptsInExecution,
    long TotalAutomaticAttempts,
    string? LastFailureCode,
    bool LastFailureRecoverable,
    DateTime? NextAttemptAtUtc,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    JsonElement? Result);
public sealed record AiJobListResponse(AiJobResponse[] Items, int Page, int PageSize, int Total);

public static class AiJobEndpoints
{
    private const int MaxRequestBytes = 4_096;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static IEndpointRouteBuilder MapAiJobEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var jobs = endpoints.MapGroup("/api/v1/ai-jobs").RequireAuthorization().WithTags("AIJobs");
        jobs.MapGet("", List).WithName("listAiJobs")
            .Produces<AiJobListResponse>().ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        jobs.MapPost("", Create).WithName("createAiJob")
            .Accepts<AiJobCreateRequest>("application/json")
            .Produces<AiJobResponse>(StatusCodes.Status202Accepted).Produces<AiJobResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        jobs.MapGet("/{jobId:guid}", Get).WithName("getAiJob")
            .Produces<AiJobResponse>().ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        jobs.MapPost("/{jobId:guid}/retry", Retry).WithName("retryAiJob")
            .Accepts<AiJobRetryRequest>("application/json")
            .Produces<AiJobResponse>(StatusCodes.Status202Accepted).Produces<AiJobResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return endpoints;
    }

    private static async Task<IResult> List(
        HttpContext context,
        AuthenticationService authentication,
        AiJobService service,
        CancellationToken cancellationToken)
    {
        var ownerUserId = await AuthorizeAsync(context, authentication, cancellationToken);
        if (ownerUserId is null) return Results.Empty;
        if (!TryParseListQuery(context, out var query, out var errors)) return await Validation(context, errors);

        var result = await service.ListAsync(ownerUserId.Value, query, cancellationToken);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new AiJobListResponse(result.Items.Select(ToResponse).ToArray(), result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> Create(
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authentication,
        AuthRateLimiter rateLimiter,
        AiJobService service,
        CancellationToken cancellationToken)
    {
        var ownerUserId = await AuthorizeAsync(context, authentication, cancellationToken);
        if (ownerUserId is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;

        var idempotencyKey = context.Request.Headers["Idempotency-Key"].ToString();
        if (idempotencyKey.Length is < 16 or > 128)
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");

        if (!IsJsonRequest(context.Request.ContentType))
            return await Problem(context, StatusCodes.Status415UnsupportedMediaType, "Unsupported Media Type", "unsupported_media_type");

        var body = await ReadBoundedBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;

        AiJobCreateRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<AiJobCreateRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return await Problem(context, StatusCodes.Status400BadRequest, "Invalid JSON", "invalid_json");
        }

        if (request is null || request.PrivateNoteId == Guid.Empty || request.ClipIds is null ||
            request.ClipIds.Length is < 1 or > 12 || request.ClipIds.Any(clipId => clipId == Guid.Empty) ||
            request.ClipIds.Distinct().Count() != request.ClipIds.Length)
        {
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        }

        var rateDecision = rateLimiter.TryConsumeAiJobCreation(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            ownerUserId.Value.ToString("N"));
        if (!rateDecision.Allowed)
        {
            context.Response.Headers.RetryAfter = rateDecision.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return await Problem(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited");
        }

        var result = await service.CreateAsync(
            ownerUserId.Value,
            request.PrivateNoteId,
            request.ClipIds,
            idempotencyKey,
            cancellationToken);
        if (result.ConflictCode is not null)
        {
            var status = result.ConflictCode switch
            {
                "not_found" => StatusCodes.Status404NotFound,
                "idempotency_conflict" or AiJobConflictCodes.SourceAlreadyProcessing => StatusCodes.Status409Conflict,
                AiJobFailureCodes.SourceDurationExceeded => StatusCodes.Status422UnprocessableEntity,
                _ => StatusCodes.Status422UnprocessableEntity
            };
            var title = status switch
            {
                StatusCodes.Status404NotFound => "Resource Not Found",
                StatusCodes.Status422UnprocessableEntity => "Validation Failed",
                _ => "Request Conflict"
            };
            return await Problem(context, status, title, result.ConflictCode);
        }

        var response = ToResponse(result.Job!);
        context.Response.Headers.CacheControl = "no-store";
        var location = $"/api/v1/ai-jobs/{response.Id:D}";
        context.Response.Headers.Location = location;
        return result.Replayed ? Results.Ok(response) : Results.Accepted(location, response);
    }

    private static async Task<IResult> Get(
        Guid jobId,
        HttpContext context,
        AuthenticationService authentication,
        AiJobService service,
        CancellationToken cancellationToken)
    {
        var ownerUserId = await AuthorizeAsync(context, authentication, cancellationToken);
        if (ownerUserId is null) return Results.Empty;
        var job = await service.GetAsync(ownerUserId.Value, jobId, cancellationToken);
        if (job is null) return await Problem(context, StatusCodes.Status404NotFound, "Resource Not Found", "not_found");
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(ToResponse(job));
    }

    private static async Task<IResult> Retry(
        Guid jobId,
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authentication,
        AuthRateLimiter rateLimiter,
        AiJobService service,
        CancellationToken cancellationToken)
    {
        var ownerUserId = await AuthorizeAsync(context, authentication, cancellationToken);
        if (ownerUserId is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;

        var rateDecision = rateLimiter.TryConsumeAiJobRetry(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            ownerUserId.Value.ToString("N"));
        if (!rateDecision.Allowed)
        {
            context.Response.Headers.RetryAfter = rateDecision.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return await Problem(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited");
        }

        var idempotencyKey = context.Request.Headers["Idempotency-Key"].ToString();
        if (idempotencyKey.Length is < 16 or > 128)
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        if (!IsJsonRequest(context.Request.ContentType))
            return await Problem(context, StatusCodes.Status415UnsupportedMediaType, "Unsupported Media Type", "unsupported_media_type");

        var body = await ReadBoundedBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;

        AiJobRetryRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<AiJobRetryRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return await Problem(context, StatusCodes.Status400BadRequest, "Invalid JSON", "invalid_json");
        }

        if (request is null || request.ExpectedExecutionNumber < 1)
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");

        var result = await service.RetryAsync(
            ownerUserId.Value, jobId, request.ExpectedExecutionNumber, idempotencyKey, cancellationToken);
        if (result.ConflictCode is not null)
        {
            var status = result.ConflictCode switch
            {
                "not_found" => StatusCodes.Status404NotFound,
                "owner_inactive" => StatusCodes.Status401Unauthorized,
                "validation_error" or AiJobFailureCodes.SourceDurationExceeded => StatusCodes.Status422UnprocessableEntity,
                _ => StatusCodes.Status409Conflict
            };
            var title = status switch
            {
                StatusCodes.Status404NotFound => "Resource Not Found",
                StatusCodes.Status401Unauthorized => "Unauthorized",
                StatusCodes.Status422UnprocessableEntity => "Validation Failed",
                _ => "Request Conflict"
            };
            return await Problem(context, status, title, result.ConflictCode);
        }

        var response = ToResponse(result.Job!);
        context.Response.Headers.Location = $"/api/v1/ai-jobs/{response.Id:D}";
        context.Response.Headers.CacheControl = "no-store";
        return result.Replayed ? Results.Ok(response) : Results.Accepted(context.Response.Headers.Location, response);
    }

    private static AiJobResponse ToResponse(AiJob job) => new(
        job.Id,
        job.PrivateNoteId,
        job.SourceClipIds,
        job.Status,
        job.ExecutionNumber,
        job.AutomaticAttemptsInExecution,
        job.TotalAutomaticAttempts,
        job.LastFailureCode,
        job.LastFailureRecoverable,
        job.NextAttemptAtUtc,
        job.CreatedAtUtc,
        job.UpdatedAtUtc,
        ParseResult(job.ResultJson));

    private static JsonElement? ParseResult(string? resultJson)
    {
        if (resultJson is null) return null;
        using var document = JsonDocument.Parse(resultJson);
        var result = document.RootElement;
        if (result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("schemaVersion", out var schemaVersion) &&
            schemaVersion.TryGetInt32(out var version) && (version is 2 or 3) &&
            JsonNode.Parse(resultJson) is JsonObject resultObject &&
            resultObject["source"] is JsonObject sourceObject &&
            sourceObject["sourceFingerprint"] is JsonValue fingerprintNode &&
            fingerprintNode.TryGetValue<string>(out var fingerprint) &&
            AiJobSourceFingerprint.IsValid(fingerprint))
        {
            sourceObject["sourceFingerprint"] = AiJobSourceFingerprint.ToCanonicalHex(fingerprint);
            using var normalizedDocument = JsonDocument.Parse(resultObject.ToJsonString());
            return normalizedDocument.RootElement.Clone();
        }

        return result.Clone();
    }

    private static async Task<Guid?> AuthorizeAsync(
        HttpContext context,
        AuthenticationService authentication,
        CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
            return null;
        }

        var identity = await authentication.GetActiveIdentityAsync(context.User, cancellationToken);
        if (identity is null)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
            return null;
        }

        return identity.User.Id;
    }

    private static bool TryParseListQuery(HttpContext context, out AiJobListQuery query, out Dictionary<string, string[]> errors)
    {
        errors = new(StringComparer.Ordinal);
        var page = ParsePositive(context.Request.Query["page"].ToString(), 1, 10_000, errors, "page");
        var pageSize = ParsePositive(context.Request.Query["pageSize"].ToString(), 25, 100, errors, "pageSize");
        Guid? privateNoteId = null;
        var noteText = context.Request.Query["privateNoteId"].ToString();
        if (!string.IsNullOrWhiteSpace(noteText))
        {
            if (Guid.TryParse(noteText, out var parsed)) privateNoteId = parsed;
            else errors["privateNoteId"] = ["privateNoteId must be a valid UUID."];
        }
        query = new AiJobListQuery(page, pageSize, privateNoteId);
        return errors.Count == 0;
    }

    private static int ParsePositive(string value, int fallback, int maximum, Dictionary<string, string[]> errors, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (int.TryParse(value, out var parsed) && parsed >= 1 && parsed <= maximum) return parsed;
        errors[name] = [$"{name} must be between 1 and {maximum}."];
        return fallback;
    }

    private static bool IsJsonRequest(string? contentType) =>
        string.Equals(contentType?.Split(';', 2)[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase);

    private static async Task<byte[]?> ReadBoundedBodyAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength > MaxRequestBytes)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large");
            return null;
        }

        await using var stream = new MemoryStream();
        var buffer = new byte[1024];
        var total = 0;
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            total += read;
            if (total > MaxRequestBytes)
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
}
