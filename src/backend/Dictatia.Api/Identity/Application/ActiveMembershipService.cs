using System.Security.Claims;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Application;

public sealed class ActiveMembershipService(DictatiaDbContext db)
{
    public async Task<Membership?> GetForUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        return await db.Memberships
            .AsNoTracking()
            .SingleOrDefaultAsync(
                membership => membership.InstanceId == Instance.SingletonId &&
                              membership.UserId == userId &&
                              membership.IsActive,
                cancellationToken);
    }

    public static bool TryGetUserId(ClaimsPrincipal principal, out Guid userId)
    {
        return Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out userId);
    }
}
