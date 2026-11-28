using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Application;

public sealed record ActiveUserListItem(Guid Id, string DisplayName, string Email);

/// <summary>
/// Resolves the display label for a responsible user without exposing user
/// identifiers to the client. Historical responsible users remain resolvable
/// because the user row is retained when membership is deactivated.
/// </summary>
public sealed class UserDisplayNameLookup(DictatiaDbContext db)
{
    public Task<IReadOnlyDictionary<Guid, string>> ResolveAsync(
        IEnumerable<Guid?> responsibleUserIds,
        CancellationToken cancellationToken) =>
        ResolveAsync(responsibleUserIds.OfType<Guid>(), cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, string>> ResolveAsync(
        IEnumerable<Guid> userIds,
        CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<Guid, string>();
        return await db.Users.AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.DisplayName, cancellationToken);
    }

    public async Task<(IReadOnlyList<ActiveUserListItem> Items, int Total)> ListActiveAsync(
        int page, int pageSize, string? search, CancellationToken cancellationToken)
    {
        var query = from user in db.Users.AsNoTracking()
                    join membership in db.Memberships.AsNoTracking()
                        on user.Id equals membership.UserId
                    where membership.InstanceId == Instance.SingletonId && membership.IsActive
                    where string.IsNullOrWhiteSpace(search) ||
                          user.DisplayName.ToUpper().Contains(search!.ToUpper()) ||
                          user.Email!.ToUpper().Contains(search.ToUpper())
                    orderby user.DisplayName, user.Email, user.Id
                    select new ActiveUserListItem(user.Id, user.DisplayName, user.Email!);

        var total = await query.CountAsync(cancellationToken);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(cancellationToken);
        return (items, total);
    }
}
