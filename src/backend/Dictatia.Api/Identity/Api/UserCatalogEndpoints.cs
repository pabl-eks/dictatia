using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Dictatia.Api.Identity.Infrastructure.Security;
using Dictatia.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Api;

/// <summary>Least-privilege user data used by shared CRM selectors.</summary>
public static class UserCatalogEndpoints
{
    public static IEndpointRouteBuilder MapUserCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/v1/users/active", ListActiveUsers)
            .WithName("listActiveUsers")
            .WithTags("Users")
            .RequireAuthorization()
            .Produces<ActiveUserListResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        return endpoints;
    }

    private static async Task<IResult> ListActiveUsers(
        HttpContext context,
        AuthenticationService authentication,
        DictatiaDbContext db,
        int page = 1,
        int pageSize = 25,
        string? q = null,
        CancellationToken cancellationToken = default)
    {
        if (!await IsAuthorizedAsync(context, authentication, cancellationToken)) return Results.Empty;
        if (page < 1 || pageSize is < 1 or > 100 || q?.Length > 100)
            return await ProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "Validation Failed", "validation_error");

        var search = q?.Trim();
        var query = from user in db.Users.AsNoTracking()
                    join membership in db.Memberships.AsNoTracking()
                        on user.Id equals membership.UserId
                    where membership.InstanceId == Instance.SingletonId && membership.IsActive
                    where string.IsNullOrWhiteSpace(search) ||
                          user.DisplayName.ToUpper().Contains(search!.ToUpper()) ||
                          user.Email!.ToUpper().Contains(search.ToUpper())
                    orderby user.DisplayName, user.Email, user.Id
                    select new ActiveUserResponse(user.Id, user.DisplayName, user.Email!);

        var total = await query.CountAsync(cancellationToken);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(cancellationToken);
        return Results.Ok(new ActiveUserListResponse(items, page, pageSize, total));
    }

    private static async Task<bool> IsAuthorizedAsync(
        HttpContext context,
        AuthenticationService authentication,
        CancellationToken cancellationToken)
    {
        if (context.User.IsIntegrationPrincipal())
        {
            if (!context.User.HasIntegrationPermission(IntegrationPermissions.ActivitiesRead))
            {
                await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status403Forbidden, "Forbidden", "forbidden");
                return false;
            }

            return true;
        }

        if (await authentication.GetActiveIdentityAsync(context.User, cancellationToken) is not { })
        {
            await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized", "unauthorized");
            return false;
        }

        return true;
    }

    private static async Task<IResult> ProblemAsync(HttpContext context, int status, string title, string code)
    {
        await ProblemDetailsResponse.WriteAsync(context, status, title, code);
        return Results.Empty;
    }
}
