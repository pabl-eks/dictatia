using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Application;

public sealed class UserAdministrationService(
    DictatiaDbContext db,
    UserManager<ApplicationUser> userManager)
{
    public async Task<UserListResponseModel> ListAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = from user in db.Users.AsNoTracking()
                    join membership in db.Memberships.AsNoTracking()
                        on user.Id equals membership.UserId
                    where membership.InstanceId == Instance.SingletonId
                    orderby user.CreatedAtUtc descending, user.Id descending
                    select new UserListItemModel(user.Id, user.Email!, user.DisplayName, membership.Role, membership.IsActive);
        var total = await query.CountAsync(cancellationToken);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(cancellationToken);
        return new UserListResponseModel(items, page, pageSize, total);
    }

    public async Task<UserStatusCommandResult> UpdateStatusAsync(Guid userId, bool isActive, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var membership = await db.Memberships.SingleOrDefaultAsync(
            item => item.InstanceId == Instance.SingletonId && item.UserId == userId,
            cancellationToken);
        var user = await userManager.FindByIdAsync(userId.ToString());
        if (membership is null || user is null)
        {
            return UserStatusCommandResult.NotFound;
        }

        if (membership.IsActive == isActive)
        {
            return UserStatusCommandResult.Conflict;
        }

        if (isActive)
        {
            membership.Activate();
        }
        else
        {
            membership.Deactivate(DateTime.UtcNow);
        }

        var stampResult = await userManager.UpdateSecurityStampAsync(user);
        if (!stampResult.Succeeded)
        {
            return UserStatusCommandResult.Conflict;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return UserStatusCommandResult.Updated(new UserStatusModel(user.Id, user.Email!, user.DisplayName, membership.Role, membership.IsActive));
    }
}

public sealed record UserListResponseModel(IReadOnlyCollection<UserListItemModel> Items, int Page, int PageSize, int TotalCount);

public sealed record UserListItemModel(Guid Id, string Email, string DisplayName, WorkspaceRole Role, bool IsActive);

public sealed record UserStatusModel(Guid Id, string Email, string DisplayName, WorkspaceRole Role, bool IsActive);

public sealed record UserStatusCommandResult(UserStatusCommandKind Kind, UserStatusModel? User)
{
    public static UserStatusCommandResult NotFound { get; } = new(UserStatusCommandKind.NotFound, null);
    public static UserStatusCommandResult Conflict { get; } = new(UserStatusCommandKind.Conflict, null);
    public static UserStatusCommandResult Updated(UserStatusModel user) => new(UserStatusCommandKind.Updated, user);
}

public enum UserStatusCommandKind
{
    NotFound,
    Conflict,
    Updated
}
