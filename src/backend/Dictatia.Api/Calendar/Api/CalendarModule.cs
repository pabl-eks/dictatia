using Dictatia.Api.Activities.Application;
using Dictatia.Api.Commitments.Application;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace Dictatia.Api.Calendar.Api;

/// <summary>Composition hooks for the read-only Calendar module.</summary>
public static class CalendarModule
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static IServiceCollection AddCalendarModule(this IServiceCollection services)
    {
        services.AddScoped<ActivityCalendarQueryService>();
        services.AddScoped<CommitmentCalendarQueryService>();
        return services;
    }

    public static IEndpointRouteBuilder MapCalendarEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/v1/calendar/activities", ListActivities)
            .WithName("listCalendarActivities")
            .WithTags("Calendar")
            .RequireAuthorization()
            .Produces<CalendarActivityList>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        endpoints.MapGet("/api/v1/calendar/commitments", ListCommitments)
            .WithName("listCalendarCommitments")
            .WithTags("Calendar")
            .RequireAuthorization()
            .Produces<CalendarCommitmentList>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return endpoints;
    }

    private static async Task<IResult> ListActivities(
        HttpContext context,
        AuthenticationService authentication,
        ActivityCalendarQueryService queryService,
        ActivityResponsibleUserLookup responsibleUsers,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!await IsAuthorizedAsync(context, authentication, IntegrationPermissions.ActivitiesRead, cancellationToken)) return Results.Empty;
        if (!CalendarQueryParser.TryParse(context.Request.Query, out var query, out var errors))
            return await ValidationAsync(context, errors);

        var page = await queryService.ListAsync(query!, cancellationToken);
        if (page.Errors.Count > 0) return await ValidationAsync(context, page.Errors);
        var labels = await responsibleUsers.ResolveAsync(page.Items.Select(item => item.ResponsibleUserId), cancellationToken);
        var response = new CalendarActivityList(
            page.Items.Select(item => new CalendarActivityItem(
                item.Id,
                item.CustomerId,
                item.Title,
                item.Type,
                item.Status,
                item.StartsAtUtc,
                item.EndsAtUtc,
                item.ResponsibleUserId,
                labels.GetValueOrDefault(item.ResponsibleUserId ?? Guid.Empty))).ToArray(),
            page.NextCursor,
            page.HasMore);
        return Results.Json(response, JsonOptions);
    }

    private static async Task<IResult> ListCommitments(
        HttpContext context,
        AuthenticationService authentication,
        CommitmentCalendarQueryService queryService,
        CommitmentAssignedUserLookup assignedUsers,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!await IsAuthorizedAsync(context, authentication, IntegrationPermissions.CommitmentsRead, cancellationToken)) return Results.Empty;
        if (!CalendarCommitmentQueryParser.TryParse(context.Request.Query, out var query, out var errors))
            return await ValidationAsync(context, errors);

        var page = await queryService.ListAsync(query!, cancellationToken);
        if (page.Errors.Count > 0) return await ValidationAsync(context, page.Errors);
        var labels = await assignedUsers.ResolveAsync(page.Items.Select(item => item.AssignedUserId), cancellationToken);
        var response = new CalendarCommitmentList(
            page.Items.Select(item => new CalendarCommitmentItem(
                item.Id,
                item.CustomerId,
                item.Description,
                item.Category,
                item.Status,
                item.DueDate,
                item.AssignedUserId,
                labels.GetValueOrDefault(item.AssignedUserId))).ToArray(),
            page.NextCursor,
            page.HasMore);
        return Results.Json(response, JsonOptions);
    }

    private static async Task<bool> IsAuthorizedAsync(HttpContext context, AuthenticationService authentication,
        string requiredIntegrationPermission, CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            if (context.User.HasIntegrationPermission(requiredIntegrationPermission)) return true;
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
            return false;
        }

        if (await authentication.GetActiveIdentityAsync(context.User, cancellationToken) is not null) return true;
        await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
        return false;
    }

    private static async Task<IResult> ValidationAsync(HttpContext context, Dictionary<string, string[]> errors)
    {
        await ProblemDetailsResponse.WriteValidationAsync(context, errors);
        return Results.Empty;
    }
}
