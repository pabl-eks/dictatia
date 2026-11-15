using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dictatia.Api.AIProcessing.Application;
using Dictatia.Api.Customers.Api;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;

namespace Dictatia.Api.AIProcessing.Api;

public sealed record AiProposalCreateRequest(string TimeZoneId);

public static class AiProposalEndpoints
{
    private const int MaxBodyBytes = 300_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    public static IEndpointRouteBuilder MapAiProposalEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/v1/ai-jobs/{jobId:guid}/proposal", Create)
            .RequireAuthorization().WithTags("AIProposals").WithName("createAiProposalFromJob")
            .Accepts<AiProposalCreateRequest>("application/json").Produces<AiProposalResponse>(StatusCodes.Status201Created)
            .Produces<AiProposalResponse>(StatusCodes.Status200OK).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        endpoints.MapGet("/api/v1/ai-proposals", List).RequireAuthorization().WithTags("AIProposals").WithName("listAiProposals")
            .Produces<AiProposalListResponse>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden);
        endpoints.MapGet("/api/v1/ai-proposals/{proposalId:guid}", Get).RequireAuthorization().WithTags("AIProposals").WithName("getAiProposal")
            .Produces<AiProposalResponse>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        endpoints.MapGet("/api/v1/ai-proposals/{proposalId:guid}/customer-matches", CustomerMatches).RequireAuthorization().WithTags("AIProposals").WithName("getAiProposalCustomerMatches")
            .Produces<AiProposalCustomerMatchesResponse>().ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        endpoints.MapPatch("/api/v1/ai-proposals/{proposalId:guid}", Update).RequireAuthorization().WithTags("AIProposals").WithName("updateAiProposalDraft")
            .Accepts<JsonObject>("application/merge-patch+json").Produces<AiProposalResponse>().ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);
        endpoints.MapPost("/api/v1/ai-proposals/{proposalId:guid}/confirm", Confirm).RequireAuthorization().WithTags("AIProposals").WithName("confirmAiProposal")
            .Produces<AiProposalConfirmationReceipt>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status428PreconditionRequired);
        endpoints.MapPost("/api/v1/ai-proposals/{proposalId:guid}/discard", Discard).RequireAuthorization().WithTags("AIProposals").WithName("discardAiProposal")
            .Produces<AiProposalResponse>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed);
        endpoints.MapPost("/api/v1/ai-proposals/{proposalId:guid}/restore", Restore).RequireAuthorization().WithTags("AIProposals").WithName("restoreAiProposal")
            .Produces<AiProposalResponse>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed);
        return endpoints;
    }

    private static async Task<IResult> Create(Guid jobId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, AuthRateLimiter rateLimiter, AiProposalService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, cancellationToken);
        if (owner is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var rateDecision = rateLimiter.TryConsumeAiProposalCreation(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", owner.Value.ToString("N"));
        if (!rateDecision.Allowed)
        {
            context.Response.Headers.RetryAfter = rateDecision.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return await Problem(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited");
        }
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        var body = await ReadBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;
        AiProposalCreateRequest? request;
        try { request = JsonSerializer.Deserialize<AiProposalCreateRequest>(body, JsonOptions); }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Invalid JSON", "invalid_json"); }
        if (request is null || string.IsNullOrWhiteSpace(request.TimeZoneId)) return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var (result, response) = await service.CreateAsync(owner.Value, jobId, request.TimeZoneId, key, cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (response is null) return await MapConflict(context, result.ConflictCode);
        SetPrivateHeaders(context, result.Proposal!.ConcurrencyToken);
        var location = $"/api/v1/ai-proposals/{response.Id:D}";
        context.Response.Headers.Location = location;
        return result.Replayed ? Results.Ok(response) : Results.Created(location, response);
    }

    private static async Task<IResult> List(HttpContext context, AuthenticationService authentication,
        AiProposalService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, cancellationToken);
        if (owner is null) return Results.Empty;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        Guid? noteId = null;
        if (!string.IsNullOrWhiteSpace(context.Request.Query["privateNoteId"]))
        {
            if (!Guid.TryParse(context.Request.Query["privateNoteId"], out var parsed)) errors["privateNoteId"] = ["privateNoteId must be a UUID."];
            else noteId = parsed;
        }
        var state = context.Request.Query["state"].ToString();
        if (state.Length > 0 && state is not ("DRAFT" or "DISCARDED" or "CONFIRMED")) errors["state"] = ["state is invalid."];
        var page = ParsePositive(context.Request.Query["page"].ToString(), 1, 10_000, "page", errors);
        var pageSize = ParsePositive(context.Request.Query["pageSize"].ToString(), 25, 100, "pageSize", errors);
        if (errors.Count > 0) return await Validation(context, errors);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(await service.ListAsync(owner.Value, new AiProposalListQuery(noteId, state, page, pageSize), cancellationToken));
    }

    private static async Task<IResult> Get(Guid proposalId, HttpContext context, AuthenticationService authentication,
        AiProposalService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, cancellationToken);
        if (owner is null) return Results.Empty;
        var (response, concurrencyToken) = await service.GetVersionedAsync(owner.Value, proposalId, cancellationToken);
        if (response is null) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        SetPrivateHeaders(context, concurrencyToken ?? Guid.Empty);
        return Results.Ok(response);
    }

    private static async Task<IResult> CustomerMatches(Guid proposalId, HttpContext context,
        AuthenticationService authentication, AiProposalService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, cancellationToken);
        if (owner is null) return Results.Empty;
        if (context.Request.Query.Count > 0)
            return await Validation(context, new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["query"] = ["Customer matches are derived from the saved private proposal; query parameters are not accepted."]
            });
        var response = await service.GetCustomerMatchesAsync(owner.Value, proposalId, cancellationToken);
        if (response is null) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(response);
    }

    private static async Task<IResult> Update(Guid proposalId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, AiProposalService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, cancellationToken);
        if (owner is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (!string.Equals(context.Request.ContentType?.Split(';', 2)[0].Trim(), "application/merge-patch+json", StringComparison.OrdinalIgnoreCase))
            return await Problem(context, StatusCodes.Status415UnsupportedMediaType, "Unsupported Media Type", "unsupported_media_type");
        var body = await ReadBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;
        JsonObject? patch;
        try { patch = JsonNode.Parse(body)?.AsObject(); }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Invalid JSON", "invalid_json"); }
        if (patch is null) return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var result = await service.UpdateAsync(owner.Value, proposalId, patch, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        return await ReadMutationResult(context, owner.Value, proposalId, result, service, cancellationToken);
    }

    private static async Task<IResult> Confirm(Guid proposalId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, AuthRateLimiter rateLimiter, AiProposalService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, cancellationToken);
        if (owner is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var rateDecision = rateLimiter.TryConsumeAiProposalConfirmation(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", owner.Value.ToString("N"));
        if (!rateDecision.Allowed)
        {
            context.Response.Headers.RetryAfter = rateDecision.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return await Problem(context, StatusCodes.Status429TooManyRequests, "Too Many Requests", "rate_limited");
        }
        var result = await service.ConfirmAsync(owner.Value, proposalId, context.Request.Headers.IfMatch.ToString(),
            context.Request.Headers["Idempotency-Key"].ToString(), cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.Receipt is null) return await MapConflict(context, result.ConflictCode);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(result.Receipt);
    }

    private static async Task<IResult> Discard(Guid proposalId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, AiProposalService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, cancellationToken);
        if (owner is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var result = await service.DiscardAsync(owner.Value, proposalId, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        return await ReadMutationResult(context, owner.Value, proposalId, result, service, cancellationToken);
    }

    private static async Task<IResult> Restore(Guid proposalId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, AiProposalService service, CancellationToken cancellationToken)
    {
        var owner = await AuthorizeAsync(context, authentication, cancellationToken);
        if (owner is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var result = await service.RestoreAsync(owner.Value, proposalId, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        return await ReadMutationResult(context, owner.Value, proposalId, result, service, cancellationToken);
    }

    private static async Task<IResult> ReadMutationResult(HttpContext context, Guid owner, Guid proposalId,
        AiProposalOperationResult result, AiProposalService service, CancellationToken cancellationToken)
    {
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.Proposal is null) return await MapConflict(context, result.ConflictCode);
        var (response, concurrencyToken) = await service.GetVersionedAsync(owner, proposalId, cancellationToken);
        if (response is null) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        SetPrivateHeaders(context, concurrencyToken ?? result.Proposal.ConcurrencyToken);
        return Results.Ok(response);
    }

    private static async Task<Guid?> AuthorizeAsync(HttpContext context, AuthenticationService authentication, CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal()) { await Problem(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden"); return null; }
        var identity = await authentication.GetActiveIdentityAsync(context.User, cancellationToken);
        if (identity is null) { await Problem(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized"); return null; }
        return identity.User.Id;
    }

    private static async Task<bool> ValidateCsrfAsync(HttpContext context, IAntiforgery antiforgery)
    {
        try { await antiforgery.ValidateRequestAsync(context); return true; }
        catch (AntiforgeryValidationException) { await Problem(context, StatusCodes.Status403Forbidden, "CSRF Validation Failed", "csrf_validation_failed"); return false; }
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength > MaxBodyBytes) { await Problem(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large"); return null; }
        await using var stream = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (stream.Length + read > MaxBodyBytes) { await Problem(context, StatusCodes.Status413PayloadTooLarge, "Payload Too Large", "payload_too_large"); return null; }
            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        return stream.ToArray();
    }

    private static int ParsePositive(string value, int fallback, int maximum, string name, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (int.TryParse(value, out var parsed) && parsed >= 1 && parsed <= maximum) return parsed;
        errors[name] = [$"{name} must be between 1 and {maximum}."];
        return fallback;
    }

    private static void SetPrivateHeaders(HttpContext context, Guid token)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.ETag = ETagUtility.Format(token);
    }

    private static async Task<IResult> MapConflict(HttpContext context, string? code)
    {
        var (status, title) = code switch
        {
            "not_found" => (StatusCodes.Status404NotFound, "Not Found"),
            "ai_job_not_completed" or "ai_job_result_unsupported" or "proposal_already_confirmed" or "proposal_discarded" or "idempotency_conflict" => (StatusCodes.Status409Conflict, "Conflict"),
            "precondition_required" => (StatusCodes.Status428PreconditionRequired, "Precondition Required"),
            "precondition_failed" => (StatusCodes.Status412PreconditionFailed, "Precondition Failed"),
            "unauthorized" => (StatusCodes.Status401Unauthorized, "Unauthorized"),
            _ => (StatusCodes.Status409Conflict, "Conflict")
        };
        await Problem(context, status, title, code ?? "conflict");
        return Results.Empty;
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
