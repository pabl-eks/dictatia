using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dictatia.Api.Commitments.Application;
using Dictatia.Api.Commitments.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Api;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;

namespace Dictatia.Api.Commitments.Api;

public static class CommitmentEndpoints
{
    private const int MaxBodyBytes = 262_144;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    public static IEndpointRouteBuilder MapCommitmentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var commitments = endpoints.MapGroup("/api/v1/commitments").RequireAuthorization().WithTags("Commitments");
        commitments.MapGet("", List).WithName("listCommitments")
            .Produces<CommitmentListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests);
        commitments.MapPost("", Create).WithName("createCommitment")
            .Accepts<CreateCommitmentRequest>("application/json")
            .Produces<Commitment>(StatusCodes.Status201Created).Produces<Commitment>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests);
        commitments.MapGet("{commitmentId:guid}", Get).WithName("getCommitment")
            .Produces<Commitment>()
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status429TooManyRequests);
        commitments.MapPatch("{commitmentId:guid}", Patch).WithName("updateCommitment")
            .Accepts<CommitmentMergePatch>("application/merge-patch+json").Produces<Commitment>()
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        commitments.MapDelete("{commitmentId:guid}", Delete).WithName("deleteCommitment")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired).ProducesProblem(StatusCodes.Status429TooManyRequests);
        return endpoints;
    }

    private static async Task<IResult> List(HttpContext context, AuthenticationService authentication,
        CommitmentService service, CommitmentAssignedUserLookup users, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        if (!TryParseListQuery(context, out var query, out var errors)) return await Validation(context, errors);
        var result = await service.ListAsync(query, cancellationToken);
        var labels = await users.ResolveAsync(result.Items.Select(item => item.AssignedUserId), cancellationToken);
        return Results.Json(
            new CommitmentListResponse(result.Items.Select(item => ToResponse(item, labels.GetValueOrDefault(item.AssignedUserId))).ToArray(), result.Page, result.PageSize, result.Total),
            JsonOptions);
    }

    private static async Task<IResult> Create(HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, CommitmentService service, CommitmentAssignedUserLookup users,
        CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length is < 16 or > 128)
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var body = await ReadBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;
        using var document = ParseDocument(body);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
            return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");
        if (!document.RootElement.TryGetProperty("description", out _) ||
            !document.RootElement.TryGetProperty("category", out _) ||
            !document.RootElement.TryGetProperty("assignedUserId", out _))
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        CreateCommitmentRequest? request;
        try { request = document.RootElement.Deserialize<CreateCommitmentRequest>(JsonOptions); }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
        if (request is null) return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");
        var result = await service.CreateAsync(new CommitmentService.CreateCommitmentCommand(request.Description, request.Category,
            request.AssignedUserId, request.DueDate, request.ActivityId, request.CustomerId), actor, key, cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is not null) return await HandleConflict(context, result.ConflictCode);
        var commitment = result.Commitment!;
        context.Response.Headers.ETag = ETagUtility.Format(commitment.ConcurrencyToken);
        context.Response.Headers.Location = $"/api/v1/commitments/{commitment.Id:D}";
        var labels = await users.ResolveAsync([commitment.AssignedUserId], cancellationToken);
        var response = ToResponse(commitment, labels.GetValueOrDefault(commitment.AssignedUserId));
        return result.Replayed
            ? Results.Json(response, JsonOptions, statusCode: StatusCodes.Status200OK)
            : Results.Json(response, JsonOptions, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> Get(Guid commitmentId, HttpContext context, AuthenticationService authentication,
        CommitmentService service, CommitmentAssignedUserLookup users, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        var commitment = await service.GetAsync(commitmentId, cancellationToken);
        if (commitment is null) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        context.Response.Headers.ETag = ETagUtility.Format(commitment.ConcurrencyToken);
        var labels = await users.ResolveAsync([commitment.AssignedUserId], cancellationToken);
        return Results.Json(ToResponse(commitment, labels.GetValueOrDefault(commitment.AssignedUserId)), JsonOptions);
    }

    private static async Task<IResult> Patch(Guid commitmentId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, CommitmentService service, CommitmentAssignedUserLookup users,
        CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        if (!(context.Request.ContentType?.StartsWith("application/merge-patch+json", StringComparison.OrdinalIgnoreCase) ?? false))
            return await Problem(context, StatusCodes.Status415UnsupportedMediaType, "Unsupported Media Type", "unsupported_media_type");
        var body = await ReadBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;
        JsonNode? node;
        try { node = JsonNode.Parse(body); }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
        if (node is not JsonObject patch) return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var result = await service.UpdateAsync(commitmentId, patch, actor, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is not null) return await HandleConflict(context, result.ConflictCode);
        var commitment = result.Commitment!;
        context.Response.Headers.ETag = ETagUtility.Format(commitment.ConcurrencyToken);
        var labels = await users.ResolveAsync([commitment.AssignedUserId], cancellationToken);
        return Results.Json(ToResponse(commitment, labels.GetValueOrDefault(commitment.AssignedUserId)), JsonOptions);
    }

    private static async Task<IResult> Delete(Guid commitmentId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, CommitmentService service, CancellationToken cancellationToken)
    {
        if (await AuthorizeAdminCookieAsync(context, authentication, cancellationToken) is null) return Results.Empty;
        if (!await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var result = await service.DeleteAsync(commitmentId, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        if (result.ConflictCode == "not_found")
            return await Problem(context, StatusCodes.Status404NotFound, "Not Found", result.ConflictCode);
        if (result.ConflictCode is not null) return await HandleConflict(context, result.ConflictCode);
        return Results.NoContent();
    }

    private static async Task<CustomerActor?> AuthorizeAsync(HttpContext context, AuthenticationService authentication,
        bool write, CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            var required = write ? IntegrationPermissions.CommitmentsWrite : IntegrationPermissions.CommitmentsRead;
            if (!context.User.HasIntegrationPermission(required) || !context.User.TryGetIntegrationId(out var integrationId))
            {
                await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
                return null;
            }
            return new CustomerActor("integration", integrationId, null, integrationId);
        }
        if (await authentication.GetActiveIdentityAsync(context.User, cancellationToken) is not { } identity)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
            return null;
        }
        return new CustomerActor("user", identity.User.Id, identity.User.Id, null);
    }

    private static async Task<CustomerActor?> AuthorizeAdminCookieAsync(HttpContext context,
        AuthenticationService authentication, CancellationToken cancellationToken)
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

        if (identity.Role != WorkspaceRole.ADMIN)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
            return null;
        }

        return new CustomerActor("user", identity.User.Id, identity.User.Id, null);
    }

    private static bool TryParseListQuery(HttpContext context, out CommitmentListQuery query, out Dictionary<string, string[]> errors)
    {
        errors = new(StringComparer.Ordinal);
        var page = ParsePositive(context.Request.Query["page"].ToString(), 1, 10_000, errors, "page");
        var pageSize = ParsePositive(context.Request.Query["pageSize"].ToString(), 25, 100, errors, "pageSize");
        var status = ParseEnum<CommitmentStatus>(context.Request.Query["status"].ToString(), "status", errors);
        var category = ParseEnum<CommitmentCategory>(context.Request.Query["category"].ToString(), "category", errors);
        var assignedUserId = ParseGuid(context.Request.Query["assignedUserId"].ToString(), "assignedUserId", errors);
        var customerId = ParseGuid(context.Request.Query["customerId"].ToString(), "customerId", errors);
        var activityId = ParseGuid(context.Request.Query["activityId"].ToString(), "activityId", errors);
        var from = ParseDate(context.Request.Query["dueDateFrom"].ToString(), "dueDateFrom", errors);
        var to = ParseDate(context.Request.Query["dueDateTo"].ToString(), "dueDateTo", errors);
        var withoutText = context.Request.Query["withoutDueDate"].ToString();
        var without = false;
        if (!string.IsNullOrWhiteSpace(withoutText) && !bool.TryParse(withoutText, out without)) errors["withoutDueDate"] = ["withoutDueDate must be a boolean."];
        if (without && (from is not null || to is not null)) errors["withoutDueDate"] = ["withoutDueDate cannot be combined with dueDateFrom or dueDateTo."];
        if (from is not null && to is not null && from > to) errors["dueDateTo"] = ["dueDateTo cannot precede dueDateFrom."];
        query = new CommitmentListQuery(page, pageSize, status, category, assignedUserId, customerId, activityId, from, to, without);
        return errors.Count == 0;
    }

    private static T? ParseEnum<T>(string value, string name, Dictionary<string, string[]> errors) where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (Enum.TryParse<T>(value, false, out var parsed) && Enum.IsDefined(parsed)) return parsed;
        errors[name] = [$"{name} has an invalid value."];
        return null;
    }

    private static Guid? ParseGuid(string value, string name, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (Guid.TryParse(value, out var parsed) && parsed != Guid.Empty) return parsed;
        errors[name] = [$"{name} must be a valid UUID."];
        return null;
    }

    private static DateOnly? ParseDate(string value, string name, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed)) return parsed;
        errors[name] = [$"{name} must be a valid calendar date (yyyy-MM-dd)."];
        return null;
    }

    private static int ParsePositive(string value, int fallback, int max, Dictionary<string, string[]> errors, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (int.TryParse(value, out var parsed) && parsed >= 1 && parsed <= max) return parsed;
        errors[name] = [$"{name} must be between 1 and {max}."];
        return fallback;
    }

    private static Commitment ToResponse(Dictatia.Api.Commitments.Domain.Commitment commitment, string? assignedUserDisplayName) =>
        new(commitment.Id, commitment.Description, commitment.Category, commitment.Status, commitment.CreationOrigin, commitment.AssignedUserId,
            assignedUserDisplayName, commitment.DueDate, commitment.ActivityId, commitment.CustomerId,
            commitment.CreatedAtUtc, commitment.UpdatedAtUtc, commitment.CreatedByUserId, commitment.CreatedByIntegrationId,
            commitment.UpdatedByUserId, commitment.UpdatedByIntegrationId);

    private static JsonDocument? ParseDocument(byte[] body)
    {
        try { return JsonDocument.Parse(body); }
        catch (JsonException) { return null; }
    }

    private static async Task<IResult> HandleConflict(HttpContext context, string code) => code switch
    {
        "not_found" or "commitment_reference_not_found" => await Problem(context, StatusCodes.Status404NotFound, "Not Found", code),
        "precondition_required" => await Problem(context, StatusCodes.Status428PreconditionRequired, "Precondition Required", code),
        "precondition_failed" => await Problem(context, StatusCodes.Status412PreconditionFailed, "Precondition Failed", code),
        _ => await Problem(context, StatusCodes.Status409Conflict, "Commitment Conflict", code)
    };

    private static async Task<bool> ValidateCsrfAsync(HttpContext context, IAntiforgery antiforgery)
    {
        try { await antiforgery.ValidateRequestAsync(context); return true; }
        catch (AntiforgeryValidationException)
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "CSRF Validation Failed", "csrf_validation_failed");
            return false;
        }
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
