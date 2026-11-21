using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Api;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Identity.Infrastructure;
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
        endpoints.MapGet("/api/v1/activities", ListGlobal).WithName("listActivities")
            .RequireAuthorization().WithTags("Activities")
            .Produces<ActivityTimelineResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        var activities = endpoints.MapGroup("/api/v1/customers/{customerId:guid}/activities")
            .RequireAuthorization().WithTags("Activities");
        activities.MapGet("", ListCustomer).WithName("listCustomerActivities")
            .Produces<ActivityTimelineResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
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

    private static async Task<IResult> ListGlobal(HttpContext context, AuthenticationService authentication,
        ActivityQueryService service, ActivityResponsibleUserLookup responsibleUsers, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        if (!TryParseTimelineQuery(context, null, out var query, out var errors, out var scopeConflict, out var cursorReferenceConflict))
        {
            if (scopeConflict) return await Problem(context, StatusCodes.Status400BadRequest, "Activity Scope Conflict", "activity_scope_conflict");
            if (cursorReferenceConflict) return await Problem(context, StatusCodes.Status400BadRequest, "Activity Cursor Reference Conflict", "activity_cursor_reference_conflict");
            return await Validation(context, errors);
        }
        return await HandleList(context, service, responsibleUsers, query, cancellationToken);
    }

    private static async Task<IResult> ListCustomer(Guid customerId, HttpContext context, AuthenticationService authentication,
        ActivityQueryService service, ActivityResponsibleUserLookup responsibleUsers, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        if (!TryParseTimelineQuery(context, customerId, out var query, out var errors, out _, out var cursorReferenceConflict))
        {
            if (cursorReferenceConflict) return await Problem(context, StatusCodes.Status400BadRequest, "Activity Cursor Reference Conflict", "activity_cursor_reference_conflict");
            return await Validation(context, errors);
        }
        return await HandleList(context, service, responsibleUsers, query, cancellationToken);
    }

    private static async Task<IResult> HandleList(HttpContext context, ActivityQueryService service,
        ActivityResponsibleUserLookup responsibleUsers, ActivityTimelineQuery query, CancellationToken cancellationToken)
    {
        var result = await service.ListAsync(query, cancellationToken);
        if (result.CustomerNotFound) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        var labels = await responsibleUsers.ResolveAsync(result.Items.Select(item => item.ResponsibleUserId), cancellationToken);
        var response = new ActivityTimelineResponse(result.Items.Select(item => ToResponse(item, labels.GetValueOrDefault(item.ResponsibleUserId ?? Guid.Empty))).ToArray(), result.NextCursor,
            result.TimelineReference!, result.HasMore, result.AsOfUtc,
            query.Section == ActivityTimelineSection.Upcoming ? ActivitySection.upcoming : ActivitySection.history);
        return Results.Json(response, JsonOptions);
    }

    private static bool TryParseTimelineQuery(HttpContext context, Guid? customerId,
        out ActivityTimelineQuery query, out Dictionary<string, string[]> errors, out bool scopeConflict,
        out bool cursorReferenceConflict)
    {
        errors = new(StringComparer.Ordinal);
        scopeConflict = false;
        cursorReferenceConflict = false;
        var customerRoute = context.Request.RouteValues.ContainsKey("customerId");
        Guid? groupId = null;
        if (!customerRoute && customerId is null && !string.IsNullOrWhiteSpace(context.Request.Query["customerId"]))
        {
            if (!Guid.TryParse(context.Request.Query["customerId"], out var parsedCustomer)) errors["customerId"] = ["customerId must be a valid UUID."];
            else customerId = parsedCustomer;
        }
        if (!customerRoute && !string.IsNullOrWhiteSpace(context.Request.Query["commercialGroupId"]))
        {
            if (!Guid.TryParse(context.Request.Query["commercialGroupId"], out var parsedGroup)) errors["commercialGroupId"] = ["commercialGroupId must be a valid UUID."];
            else groupId = parsedGroup;
        }
        if (!customerRoute && customerId is not null && groupId is not null) scopeConflict = true;

        ActivityType? type = null;
        var typeText = context.Request.Query["type"].ToString();
        if (!string.IsNullOrWhiteSpace(typeText))
        {
            if (Enum.TryParse(typeText, false, out ActivityType parsedType)) type = parsedType;
            else errors["type"] = ["type must be VISIT, CALL, EMAIL, MEETING or MESSAGE."];
        }
        ActivityStatus? status = null;
        var statusText = context.Request.Query["status"].ToString();
        if (!string.IsNullOrWhiteSpace(statusText))
        {
            if (Enum.TryParse(statusText, false, out ActivityStatus parsedStatus)) status = parsedStatus;
            else errors["status"] = ["status must be PLANNED, COMPLETED or CANCELLED."];
        }
        var queryText = context.Request.Query["q"].ToString().Trim();
        if (queryText.Length > 100) errors["q"] = ["q must not exceed 100 characters."];
        var from = ParseDate(context.Request.Query["fromUtc"].ToString(), "fromUtc", errors);
        var to = ParseDate(context.Request.Query["toUtc"].ToString(), "toUtc", errors);
        if (from is not null && to is not null && from > to) errors["toUtc"] = ["toUtc cannot precede fromUtc."];
        var sectionText = context.Request.Query["section"].ToString();
        var section = string.IsNullOrWhiteSpace(sectionText) ? ActivityTimelineSection.Upcoming : sectionText switch
        {
            "upcoming" => ActivityTimelineSection.Upcoming,
            "history" => ActivityTimelineSection.History,
            _ => (ActivityTimelineSection?)null
        };
        if (section is null) errors["section"] = ["section must be upcoming or history."];
        var cursor = context.Request.Query["cursor"].ToString();
        if (cursor.Length > 2048) errors["cursor"] = ["cursor must not exceed 2048 characters."];
        var timelineReference = context.Request.Query["timelineReference"].ToString();
        if (timelineReference.Length > 2048) errors["timelineReference"] = ["timelineReference must not exceed 2048 characters."];
        cursorReferenceConflict = !string.IsNullOrWhiteSpace(cursor) && !string.IsNullOrWhiteSpace(timelineReference);
        var limit = 25;
        var limitText = context.Request.Query["limit"].ToString();
        if (!string.IsNullOrWhiteSpace(limitText) && (!int.TryParse(limitText, out limit) || limit is < 1 or > 100)) errors["limit"] = ["limit must be between 1 and 100."];
        query = new ActivityTimelineQuery(customerId, groupId, type, status, string.IsNullOrWhiteSpace(queryText) ? null : queryText,
            from, to, section ?? ActivityTimelineSection.Upcoming,
            string.IsNullOrWhiteSpace(cursor) ? null : cursor,
            string.IsNullOrWhiteSpace(timelineReference) ? null : timelineReference,
            limit, customerRoute);
        return errors.Count == 0 && !scopeConflict && !cursorReferenceConflict;
    }

    private static DateTime? ParseDate(string value, string name, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (DateTimeOffset.TryParse(value, null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsed)) return parsed.UtcDateTime;
        errors[name] = [$"{name} must be a valid UTC date-time."];
        return null;
    }

    private static async Task<IResult> Create(Guid customerId, HttpContext context, IAntiforgery antiforgery,
        AuthenticationService authentication, ActivityService service, ActivityResponsibleUserLookup responsibleUsers, CancellationToken cancellationToken)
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
                !document.RootElement.TryGetProperty("title", out _) ||
                !document.RootElement.TryGetProperty("type", out _) ||
                !document.RootElement.TryGetProperty("startsAtUtc", out _))
                return await Problem(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");
            request = document.RootElement.Deserialize<CreateActivityRequest>(JsonOptions);
        }
        catch (JsonException) { return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json"); }
        if (request is null) return await Problem(context, StatusCodes.Status400BadRequest, "Bad Request", "invalid_json");
        var result = await service.CreateAsync(customerId,
            new ActivityService.CreateActivityCommand(request.Title, request.Type, request.Status ?? ActivityStatus.PLANNED,
                request.StartsAtUtc, request.EndsAtUtc, request.Notes, request.Summary, request.Location,
                request.ResponsibleUserId, request.ContactIds, request.Coordinates?.Latitude, request.Coordinates?.Longitude), actor, key, cancellationToken);
        return await HandleCreate(context, customerId, result, responsibleUsers, cancellationToken);
    }

    private static async Task<IResult> Get(Guid customerId, Guid activityId, HttpContext context,
        AuthenticationService authentication, ActivityService service, ActivityResponsibleUserLookup responsibleUsers, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(context, authentication, false, cancellationToken) is null) return Results.Empty;
        var activity = await service.GetAsync(customerId, activityId, cancellationToken);
        if (activity is null) return await Problem(context, StatusCodes.Status404NotFound, "Not Found", "not_found");
        context.Response.Headers.ETag = ETagUtility.Format(activity.ConcurrencyToken);
        var labels = await responsibleUsers.ResolveAsync([activity.ResponsibleUserId], cancellationToken);
        return Results.Json(ToResponse(activity, labels.GetValueOrDefault(activity.ResponsibleUserId ?? Guid.Empty)), JsonOptions);
    }

    private static async Task<IResult> Patch(Guid customerId, Guid activityId, HttpContext context,
        IAntiforgery antiforgery, AuthenticationService authentication, ActivityService service,
        ActivityResponsibleUserLookup responsibleUsers, CancellationToken cancellationToken)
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
        var labels = await responsibleUsers.ResolveAsync([result.Activity.ResponsibleUserId], cancellationToken);
        return Results.Json(ToResponse(result.Activity, labels.GetValueOrDefault(result.Activity.ResponsibleUserId ?? Guid.Empty)), JsonOptions);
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

    private static async Task<IResult> HandleCreate(HttpContext context, Guid customerId, ActivityCreateResult result,
        ActivityResponsibleUserLookup responsibleUsers, CancellationToken cancellationToken)
    {
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        if (result.ConflictCode is "not_found") return await Problem(context, StatusCodes.Status404NotFound, "Not Found", result.ConflictCode);
        if (result.ConflictCode is not null) return await Problem(context, StatusCodes.Status409Conflict, "Activity Conflict", result.ConflictCode);
        var activity = result.Activity!;
        context.Response.Headers.ETag = ETagUtility.Format(activity.ConcurrencyToken);
        context.Response.Headers.Location = $"/api/v1/customers/{customerId:D}/activities/{activity.Id:D}";
        var labels = await responsibleUsers.ResolveAsync([activity.ResponsibleUserId], cancellationToken);
        return Results.Json(ToResponse(activity, labels.GetValueOrDefault(activity.ResponsibleUserId ?? Guid.Empty)), JsonOptions, statusCode: result.Replayed ? StatusCodes.Status200OK : StatusCodes.Status201Created);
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

    private static Activity ToResponse(Dictatia.Api.Activities.Domain.Activity activity, string? responsibleUserDisplayName = null) => new(
        activity.Id, activity.CustomerId, activity.Title, activity.Type, activity.Status, activity.CreationOrigin,
        activity.StartsAtUtc, activity.EndsAtUtc,
        activity.Notes, activity.Summary, activity.Location,
        activity.Latitude is { } latitude && activity.Longitude is { } longitude ? new ActivityCoordinatesResponse(latitude, longitude) : null,
        activity.ResponsibleUserId,
        responsibleUserDisplayName, activity.Contacts.Select(link => link.ContactId).OrderBy(id => id).ToArray(), activity.CreatedAtUtc,
        activity.UpdatedAtUtc, activity.CreatedByUserId, activity.CreatedByIntegrationId,
        activity.UpdatedByUserId, activity.UpdatedByIntegrationId);
}

