using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Api;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;

namespace Dictatia.Api.Activities.Api;

public static class ActivityEndpoints
{
    private const int MaxBodyBytes = 262_144;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    public static IEndpointRouteBuilder MapActivityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var activities = endpoints.MapGroup("/api/v1/customers/{customerId:guid}/activities")
            .RequireAuthorization().WithTags("Activities");
        activities.MapPost("", Create).WithName("createCustomerActivity")
            .Accepts<CreateActivityRequest>("application/json")
            .Produces<Activity>(StatusCodes.Status201Created).Produces<Activity>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests);
        activities.MapGet("/{activityId:guid}", Get).WithName("getCustomerActivity")
            .Produces<Activity>().ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        activities.MapPatch("/{activityId:guid}", Patch).WithName("updateCustomerActivity")
            .Accepts<ActivityMergePatch>("application/merge-patch+json").Produces<Activity>()
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        activities.MapDelete("/{activityId:guid}", Delete).WithName("deleteCustomerActivity")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired).ProducesProblem(StatusCodes.Status429TooManyRequests);
        return endpoints;
    }

    private static async Task<IResult> Create(Guid customerId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, ActivityService service, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length is < 16 or > 128)
            return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
        var body = await ReadBodyAsync(context, cancellationToken);
        if (body is null) return Results.Empty;
        CreateActivityRequest? request;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("type", out _) ||
                !document.RootElement.TryGetProperty("startsAtUtc", out _))
                return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
            request = document.RootElement.Deserialize<CreateActivityRequest>(JsonOptions);
        }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
        if (request is null) return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");
        var result = await service.CreateAsync(customerId,
            new ActivityService.CreateActivityCommand(request.Type, request.Status ?? ActivityStatus.PLANNED,
                request.StartsAtUtc, request.EndsAtUtc, request.Notes, request.Summary, request.Location,
                request.ResponsibleUserId, request.ContactIds), actor, key, cancellationToken);
        return await HandleCreate(context, customerId, result);
    }

    private static async Task<IResult> Get(Guid customerId, Guid activityId, HttpContext context,
        AuthenticationService authentication, ActivityService service, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        var activity = await service.GetAsync(customerId, activityId, cancellationToken);
        if (activity is null) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        context.Response.Headers.ETag = ETagUtility.Format(activity.ConcurrencyToken);
        return Results.Json(ToResponse(activity), JsonOptions);
    }

    private static async Task<IResult> Patch(Guid customerId, Guid activityId, HttpContext context,
        IAntiforgery antiforgery, AuthenticationService authentication, ActivityService service,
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
        var result = await service.UpdateAsync(customerId, activityId, patch, actor, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is not null) return await HandleMutationConflict(context, result.ConflictCode);
        context.Response.Headers.ETag = ETagUtility.Format(result.Activity!.ConcurrencyToken);
        return Results.Json(ToResponse(result.Activity), JsonOptions);
    }

    private static async Task<IResult> Delete(Guid customerId, Guid activityId, HttpContext context,
        IAntiforgery antiforgery, AuthenticationService authentication, ActivityService service,
        CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(context, authentication, true, cancellationToken);
        if (actor is null) return Results.Empty;
        if (actor.Kind == "user" && !await ValidateCsrfAsync(context, antiforgery)) return Results.Empty;
        var result = await service.DeleteAsync(customerId, activityId, context.Request.Headers.IfMatch.ToString(), cancellationToken);
        if (result.ConflictCode is not null) return await HandleMutationConflict(context, result.ConflictCode);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleCreate(HttpContext context, Guid customerId, ActivityCreateResult result)
    {
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is "not_found") return await Problem(context, StatusCodes.Status404NotFound, "Not Found", result.ConflictCode);
        if (result.ConflictCode is not null) return await Problem(context, StatusCodes.Status409Conflict, "Activity Conflict", result.ConflictCode);
        var activity = result.Activity!;
        context.Response.Headers.ETag = ETagUtility.Format(activity.ConcurrencyToken);
        context.Response.Headers.Location = $"/api/v1/customers/{customerId:D}/activities/{activity.Id:D}";
        return Results.Json(ToResponse(activity), JsonOptions, statusCode: result.Replayed ? StatusCodes.Status200OK : StatusCodes.Status201Created);
    }

    private static Task<IResult> HandleMutationConflict(HttpContext context, string code) => code switch
    {
        "not_found" => Problem(context, StatusCodes.Status404NotFound, "Not Found", code),
        "precondition_required" => Problem(context, StatusCodes.Status428PreconditionRequired, "Precondition Required", code),
        "precondition_failed" => Problem(context, StatusCodes.Status412PreconditionFailed, "Precondition Failed", code),
        _ => Problem(context, StatusCodes.Status409Conflict, "Activity Conflict", code)
    };

    private static async Task<CustomerActor?> AuthorizeAsync(HttpContext context, AuthenticationService authentication,
        bool write, CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            var required = write ? IntegrationPermissions.ActivitiesWrite : IntegrationPermissions.ActivitiesRead;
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
        try { await antiforgery.ValidateRequestAsync(context); return true; }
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

    private static Activity ToResponse(Dictatia.Api.Activities.Domain.Activity activity) => new(
        activity.Id, activity.CustomerId, activity.Type, activity.Status, activity.StartsAtUtc, activity.EndsAtUtc,
        activity.Notes, activity.Summary, activity.Location, activity.ResponsibleUserId,
        activity.Contacts.Select(link => link.ContactId).OrderBy(id => id).ToArray(), activity.CreatedAtUtc,
        activity.UpdatedAtUtc, activity.CreatedByUserId, activity.CreatedByIntegrationId,
        activity.UpdatedByUserId, activity.UpdatedByIntegrationId);
}

