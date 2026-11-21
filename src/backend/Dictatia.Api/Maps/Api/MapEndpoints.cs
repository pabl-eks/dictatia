using System.Globalization;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Customers.Application;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Dictatia.Api.Maps.Application;

namespace Dictatia.Api.Maps.Api;

public static class MapEndpoints
{
    public static IEndpointRouteBuilder MapMapEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var maps = endpoints.MapGroup("/api/v1/maps").RequireAuthorization().WithTags("Maps");
        maps.MapGet("customers/extent", GetCustomerExtent).WithName("getMapCustomerExtent")
            .Produces<MapCustomerExtentResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests);
        maps.MapGet("customers", ListCustomers).WithName("listMapCustomers")
            .Produces<MapCustomerListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests);
        maps.MapGet("visits", ListVisits).WithName("listMapVisits")
            .Produces<MapVisitListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests);
        return endpoints;
    }

    private static async Task<IResult> GetCustomerExtent(
        HttpContext context,
        AuthenticationService authentication,
        AuthRateLimiter rateLimiter,
        MapQueryService queries,
        CancellationToken cancellationToken)
    {
        if (!await AuthorizeAsync(context, authentication, requireActivityRead: false, cancellationToken)) return Results.Empty;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (!TryParseGuid(context, "customerId", out var customerId, errors) ||
            !TryParseGuid(context, "commercialGroupId", out var groupId, errors))
            return await Validation(context, errors);

        bool? isActive = null;
        var activeText = context.Request.Query["isActive"].ToString();
        if (!string.IsNullOrWhiteSpace(activeText))
        {
            if (!bool.TryParse(activeText, out var parsedActive)) errors["isActive"] = ["isActive must be true or false."];
            else isActive = parsedActive;
        }
        if (errors.Count > 0) return await Validation(context, errors);

        var rateLimit = rateLimiter.TryConsume("map-customer-extent",
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown", normalizedIdentity: null,
            ipLimit: 120, identityLimit: 0);
        if (!rateLimit.Allowed)
        {
            context.Response.Headers.RetryAfter = rateLimit.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status429TooManyRequests,
                "Too Many Requests", "rate_limited");
            return Results.Empty;
        }

        var extent = await queries.GetCustomerExtentAsync(new MapCustomerExtentQuery(customerId, groupId, isActive), cancellationToken);
        context.Response.Headers.CacheControl = "no-store";
        var bounds = extent is null
            ? null
            : new MapCoordinateBounds(
                new MapCoordinates(extent.South, extent.West),
                new MapCoordinates(extent.North, extent.East));
        return Results.Ok(new MapCustomerExtentResponse(bounds));
    }

    private static async Task<IResult> ListCustomers(
        HttpContext context,
        AuthenticationService authentication,
        MapQueryService queries,
        CancellationToken cancellationToken)
    {
        if (!await AuthorizeAsync(context, authentication, requireActivityRead: false, cancellationToken)) return Results.Empty;
        if (!TryParseViewportAndPaging(context, out var viewport, out var limit, out var cursor, out var errors))
            return await Validation(context, errors);
        if (!TryParseGuid(context, "customerId", out var customerId, errors) ||
            !TryParseGuid(context, "commercialGroupId", out var groupId, errors))
            return await Validation(context, errors);

        bool? isActive = null;
        var activeText = context.Request.Query["isActive"].ToString();
        if (!string.IsNullOrWhiteSpace(activeText))
        {
            if (!bool.TryParse(activeText, out var parsedActive)) errors["isActive"] = ["isActive must be true or false."];
            else isActive = parsedActive;
        }
        if (errors.Count > 0) return await Validation(context, errors);

        var result = await queries.ListCustomersAsync(new MapCustomerQuery(viewport, customerId, groupId, isActive, limit, cursor), cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new MapCustomerListResponse(result.Items, result.NextCursor, result.HasMore));
    }

    private static async Task<IResult> ListVisits(
        HttpContext context,
        AuthenticationService authentication,
        MapQueryService queries,
        CancellationToken cancellationToken)
    {
        if (!await AuthorizeAsync(context, authentication, requireActivityRead: true, cancellationToken)) return Results.Empty;
        if (!TryParseViewportAndPaging(context, out var viewport, out var limit, out var cursor, out var errors))
            return await Validation(context, errors);

        if (!TryParseUtcInstant(context.Request.Query["fromUtc"].ToString(), out var fromUtc))
            errors["fromUtc"] = ["fromUtc must be a date-time with an explicit UTC offset."];
        if (!TryParseUtcInstant(context.Request.Query["toUtc"].ToString(), out var toUtc))
            errors["toUtc"] = ["toUtc must be a date-time with an explicit UTC offset."];
        if (errors.Count > 0) return await Validation(context, errors);

        if (!TryParseGuid(context, "customerId", out var customerId, errors) ||
            !TryParseGuid(context, "commercialGroupId", out var groupId, errors) ||
            !TryParseGuid(context, "responsibleUserId", out var responsibleUserId, errors))
            return await Validation(context, errors);

        ActivityStatus? status = null;
        var statusText = context.Request.Query["status"].ToString();
        if (!string.IsNullOrWhiteSpace(statusText))
        {
            if (!Enum.TryParse(statusText, ignoreCase: false, out ActivityStatus parsedStatus) || !Enum.IsDefined(parsedStatus))
                errors["status"] = ["status must be PLANNED, COMPLETED or CANCELLED."];
            else status = parsedStatus;
        }
        if (errors.Count > 0) return await Validation(context, errors);

        var result = await queries.ListVisitsAsync(new MapVisitQuery(viewport, fromUtc, toUtc, customerId,
            groupId, responsibleUserId, status, limit, cursor), cancellationToken);
        if (result.Errors.Count > 0) return await Validation(context, result.Errors);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new MapVisitListResponse(result.Items, result.NextCursor, result.HasMore));
    }

    private static async Task<bool> AuthorizeAsync(
        HttpContext context,
        AuthenticationService authentication,
        bool requireActivityRead,
        CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            var allowed = context.User.HasIntegrationPermission(IntegrationPermissions.CustomersRead) &&
                (!requireActivityRead || context.User.HasIntegrationPermission(IntegrationPermissions.ActivitiesRead));
            if (allowed && context.User.TryGetIntegrationId(out _)) return true;
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
            return false;
        }

        if (await authentication.GetActiveIdentityAsync(context.User, cancellationToken) is not null) return true;
        await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
        return false;
    }

    private static bool TryParseViewportAndPaging(
        HttpContext context,
        out MapViewport viewport,
        out int limit,
        out string? cursor,
        out Dictionary<string, string[]> errors)
    {
        errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var west = ParseBound(context, "west", -180m, 180m, errors);
        var south = ParseBound(context, "south", -90m, 90m, errors);
        var east = ParseBound(context, "east", -180m, 180m, errors);
        var north = ParseBound(context, "north", -90m, 90m, errors);
        viewport = new MapViewport(west, south, east, north);
        if (errors.Count == 0 && !viewport.IsValid)
            errors["bounds"] = ["Bounds must be valid WGS84 values with south less than north and unequal west/east; west greater than east denotes antimeridian crossing."];

        limit = 100;
        var limitText = context.Request.Query["limit"].ToString();
        if (!string.IsNullOrWhiteSpace(limitText) && (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > 200))
            errors["limit"] = ["limit must be between 1 and 200."];
        cursor = context.Request.Query["cursor"].ToString();
        if (cursor.Length > 2048) errors["cursor"] = ["cursor must not exceed 2048 characters."];
        return errors.Count == 0;
    }

    private static decimal ParseBound(HttpContext context, string name, decimal minimum, decimal maximum,
        Dictionary<string, string[]> errors)
    {
        var text = context.Request.Query[name].ToString();
        if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < minimum || value > maximum)
        {
            errors[name] = [$"{name} must be a finite WGS84 number between {minimum} and {maximum}."];
            return 0;
        }
        return value;
    }

    private static bool TryParseGuid(HttpContext context, string name, out Guid? value, Dictionary<string, string[]> errors)
    {
        var text = context.Request.Query[name].ToString();
        if (string.IsNullOrWhiteSpace(text))
        {
            value = null;
            return true;
        }
        if (Guid.TryParse(text, out var parsed) && parsed != Guid.Empty)
        {
            value = parsed;
            return true;
        }
        value = null;
        errors[name] = [$"{name} must be a non-empty UUID."];
        return false;
    }

    private static bool TryParseUtcInstant(string value, out DateTimeOffset parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(value) || !HasExplicitOffset(value) ||
            !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
            return false;
        parsed = result;
        return true;
    }

    private static bool HasExplicitOffset(string value)
    {
        var timeSeparator = value.IndexOf('T');
        if (timeSeparator < 0) timeSeparator = value.IndexOf('t');
        if (timeSeparator < 0) return false;
        var time = value[(timeSeparator + 1)..];
        return time.EndsWith('Z') || time.EndsWith('z') ||
            time.LastIndexOf('+') > 0 || time.LastIndexOf('-') > 0;
    }

    private static async Task<IResult> Validation(HttpContext context, Dictionary<string, string[]> errors)
    {
        await ProblemDetailsResponse.WriteValidationAsync(context, errors);
        return Results.Empty;
    }
}
