using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Activities.Application;

/// <summary>
/// Resolves the display label for a responsible user without exposing user
/// identifiers to the client. Historical responsible users remain resolvable
/// because the user row is retained when membership is deactivated.
/// </summary>
public sealed class ActivityResponsibleUserLookup(DictatiaDbContext db)
{
    public async Task<IReadOnlyDictionary<Guid, string>> ResolveAsync(
        IEnumerable<Guid?> responsibleUserIds,
        CancellationToken cancellationToken)
    {
        var ids = responsibleUserIds.Where(id => id is not null).Select(id => id!.Value).Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<Guid, string>();
        return await db.Users.AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.DisplayName, cancellationToken);
    }
}
