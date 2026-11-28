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

    /// <summary>Holds an active membership row stable through a caller-owned transaction.</summary>
    public Task<Membership?> LockForUserAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Memberships.FromSqlInterpolated($"""
                SELECT * FROM "dictatia"."Memberships"
                WHERE "InstanceId" = {Instance.SingletonId}
                  AND "UserId" = {userId}
                  AND "IsActive" = TRUE
                FOR SHARE
                """)
            .SingleOrDefaultAsync(cancellationToken);

    public Task<bool> IsActiveAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Memberships.AsNoTracking().AnyAsync(
            membership => membership.InstanceId == Instance.SingletonId && membership.UserId == userId && membership.IsActive,
            cancellationToken);

    public async Task<bool> LockActiveAsync(Guid userId, CancellationToken cancellationToken) =>
        await LockForUserAsync(userId, cancellationToken) is not null;

    public static bool TryGetUserId(ClaimsPrincipal principal, out Guid userId)
    {
        return Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out userId);
    }
}
