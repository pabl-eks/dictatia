using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;

namespace Dictatia.Api.Customers.Api;

public static class CommercialGroupEndpoints
{
    private const int MaxBodyBytes = 262_144;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static IEndpointRouteBuilder MapCommercialGroupEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var groups = endpoints.MapGroup("/api/v1/commercial-groups").RequireAuthorization().WithTags("CommercialGroups");
        groups.MapGet("", List).WithName("listCommercialGroups")
            .Produces<CommercialGroupListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests);
        groups.MapPost("", Create).WithName("createCommercialGroup")
            .Accepts<CreateCommercialGroupRequest>("application/json")
            .Produces<CommercialGroupResponse>(StatusCodes.Status201Created).Produces<CommercialGroupResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests);
        groups.MapGet("{groupId:guid}", Get).WithName("getCommercialGroup")
            .Produces<CommercialGroupResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status429TooManyRequests);
        groups.MapPatch("{groupId:guid}", Patch).WithName("updateCommercialGroup")
            .Accepts<JsonObject>("application/merge-patch+json").Produces<CommercialGroupResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        groups.MapDelete("{groupId:guid}", Delete).WithName("deleteCommercialGroup")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return endpoints;
    }

    private static async Task<IResult> List(
        HttpContext context,
        AuthenticationService authentication,
        CommercialGroupService service,
        CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        if (!TryParseListQuery(context, out var query, out var errors)) return await Validation(context, errors);
        var result = await service.ListAsync(query, cancellationToken);
        return Results.Ok(new CommercialGroupListResponse(
            result.Items.Select(ToResponse).ToArray(), result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> Create(
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authentication,
        CommercialGroupService service,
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
        if (document is null) return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");
        CreateCommercialGroupRequest? request;
        try { request = document.RootElement.Deserialize<CreateCommercialGroupRequest>(JsonOptions); }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
        if (request is null) return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");
        var result = await service.CreateAsync(request.Name, request.Description, actor, key,
            CanonicalJson.Fingerprint(document), cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is not null) return await Conflict(context, result.ConflictCode);
        var response = ToResponse(result.Group!);
        context.Response.Headers.ETag = ETagUtility.Format(result.Group!.ConcurrencyToken);
        context.Response.Headers.Location = $"/api/v1/commercial-groups/{result.Group.Id:D}";
        return result.Replayed
            ? Results.Ok(response)
            : Results.Created(context.Response.Headers.Location.ToString(), response);
    }

    private static async Task<IResult> Get(
        Guid groupId,
        HttpContext context,
        AuthenticationService authentication,
        CommercialGroupService service,
        CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        var group = await service.GetAsync(groupId, cancellationToken);
        if (group is null) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        context.Response.Headers.ETag = ETagUtility.Format(group.ConcurrencyToken);
        return Results.Ok(ToResponse(group));
    }

    private static async Task<IResult> Patch(
        Guid groupId,
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authentication,
        CommercialGroupService service,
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
        var result = await service.UpdateAsync(groupId, patch, actor, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        return await HandleMutation(context, result);
    }

    private static async Task<IResult> Delete(
        Guid groupId,
        HttpContext context,
        IAntiforgery antiforgery,
        AuthenticationService authentication,
        CommercialGroupService service,
        CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var result = await service.DeleteAsync(groupId, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        if (result.ConflictCode is "not_found") return await Problem(context, StatusCodes.Status404NotFound, "Not Found", result.ConflictCode);
        if (result.ConflictCode is "precondition_required") return await Problem(context, StatusCodes.Status428PreconditionRequired, "Precondition Required", result.ConflictCode);
        if (result.ConflictCode is "precondition_failed") return await Problem(context, StatusCodes.Status412PreconditionFailed, "Precondition Failed", result.ConflictCode);
        if (result.ConflictCode is not null) return await Conflict(context, result.ConflictCode);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleMutation(HttpContext context, CommercialGroupMutationResult result)
    {
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is "not_found") return await Problem(context, StatusCodes.Status404NotFound, "Not Found", result.ConflictCode);
        if (result.ConflictCode is "precondition_required") return await Problem(context, StatusCodes.Status428PreconditionRequired, "Precondition Required", result.ConflictCode);
        if (result.ConflictCode is "precondition_failed") return await Problem(context, StatusCodes.Status412PreconditionFailed, "Precondition Failed", result.ConflictCode);
        if (result.ConflictCode is not null) return await Conflict(context, result.ConflictCode);
        context.Response.Headers.ETag = ETagUtility.Format(result.Group!.ConcurrencyToken);
        return Results.Ok(ToResponse(result.Group));
    }

    private static async Task<CustomerActor?> AuthorizeAsync(
        HttpContext context,
        AuthenticationService authentication,
        bool write,
        CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            var required = write ? IntegrationPermissions.CustomersWrite : IntegrationPermissions.CustomersRead;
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

    private static bool TryParseListQuery(HttpContext context, out CommercialGroupListQuery query, out Dictionary<string, string[]> errors)
    {
        errors = new(StringComparer.Ordinal);
        var page = ParsePositive(context.Request.Query["page"].ToString(), 1, 10_000, errors, "page");
        var pageSize = ParsePositive(context.Request.Query["pageSize"].ToString(), 25, 100, errors, "pageSize");
        var text = context.Request.Query["query"].ToString();
        if (text.Length > 100) errors["query"] = ["query must not exceed 100 characters."];
        query = new CommercialGroupListQuery(string.IsNullOrWhiteSpace(text) ? null : text, page, pageSize);
        return errors.Count == 0;
    }

    private static int ParsePositive(string value, int fallback, int max, Dictionary<string, string[]> errors, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (int.TryParse(value, out var parsed) && parsed >= 1 && parsed <= max) return parsed;
        errors[name] = [$"{name} must be between 1 and {max}."];
        return fallback;
    }

    private static JsonDocument? ParseDocument(byte[] body)
    {
        try { return JsonDocument.Parse(body); }
        catch (JsonException) { return null; }
    }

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

    private static Task<IResult> Conflict(HttpContext context, string code) =>
        Problem(context, StatusCodes.Status409Conflict, "Commercial Group Conflict", code);

    private static CommercialGroupResponse ToResponse(CommercialGroup group) =>
        new(group.Id, group.Name, group.Description, group.CreatedAtUtc, group.UpdatedAtUtc,
            group.CreatedByUserId, group.CreatedByIntegrationId, group.UpdatedByUserId, group.UpdatedByIntegrationId);
}
