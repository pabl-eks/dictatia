using Dictatia.Api.Activities.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Activities.Application;

public sealed record ActivityMapProjectionQuery(
    decimal West,
    decimal South,
    decimal East,
    decimal North,
    DateTime FromUtc,
    DateTime ToUtc,
    Guid? CustomerId,
    Guid? ResponsibleUserId,
    ActivityStatus? Status,
    DateTime? AfterStartsAtUtc,
    Guid? AfterActivityId,
    int Take);

public sealed record ActivityMapProjection(
    Guid ActivityId,
    Guid CustomerId,
    string Title,
    ActivityStatus Status,
    DateTime StartsAtUtc,
    decimal Latitude,
    decimal Longitude);

public sealed record ActivityMapProjectionPage(IReadOnlyList<ActivityMapProjection> Items, bool HasMore);

/// <summary>Activity-owned, bounded VISIT map projection. Customer labels are resolved by the Customer module.</summary>
public sealed class ActivityMapQueryService(DictatiaDbContext db)
{
    public async Task<ActivityMapProjectionPage> ListVisitsAsync(ActivityMapProjectionQuery request, CancellationToken cancellationToken)
    {
        var query = db.Activities.AsNoTracking()
            .Where(activity => activity.Type == ActivityType.VISIT &&
                activity.Latitude != null && activity.Longitude != null &&
                activity.StartsAtUtc >= request.FromUtc && activity.StartsAtUtc < request.ToUtc &&
                activity.Latitude >= request.South && activity.Latitude <= request.North &&
                (request.West <= request.East
                    ? activity.Longitude >= request.West && activity.Longitude <= request.East
                    : activity.Longitude >= request.West || activity.Longitude <= request.East));

        if (request.CustomerId is { } customerId) query = query.Where(activity => activity.CustomerId == customerId);
        if (request.ResponsibleUserId is { } responsibleUserId)
            query = query.Where(activity => activity.ResponsibleUserId == responsibleUserId);
        if (request.Status is { } status) query = query.Where(activity => activity.Status == status);
        if (request.AfterStartsAtUtc is { } afterStart && request.AfterActivityId is { } afterId)
            query = query.Where(activity => activity.StartsAtUtc > afterStart ||
                (activity.StartsAtUtc == afterStart && activity.Id.CompareTo(afterId) > 0));

        var rows = await query.OrderBy(activity => activity.StartsAtUtc).ThenBy(activity => activity.Id)
            .Select(activity => new ActivityMapProjection(
                activity.Id,
                activity.CustomerId,
                activity.Title,
                activity.Status,
                activity.StartsAtUtc,
                activity.Latitude!.Value,
                activity.Longitude!.Value))
            .Take(request.Take + 1)
            .ToListAsync(cancellationToken);
        var hasMore = rows.Count > request.Take;
        if (hasMore) rows.RemoveAt(rows.Count - 1);
        return new ActivityMapProjectionPage(rows, hasMore);
    }
}
