using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Activities.Application;

public sealed class ActivityReferenceChecker(DictatiaDbContext db) : ICustomerActivityReferenceChecker, IContactActivityReferenceChecker, IActivityCustomerReferenceChecker
{
    public Task<bool> HasActivitiesAsync(Guid customerId, CancellationToken cancellationToken) =>
        db.Activities.AsNoTracking().AnyAsync(activity => activity.CustomerId == customerId, cancellationToken);

    Task<bool> IContactActivityReferenceChecker.HasActivitiesAsync(Guid contactId, CancellationToken cancellationToken) =>
        db.ActivityContacts.AsNoTracking().AnyAsync(link => link.ContactId == contactId, cancellationToken);

    public Task<Guid?> GetCustomerIdAsync(Guid activityId, CancellationToken cancellationToken) =>
        db.Activities.AsNoTracking().Where(activity => activity.Id == activityId)
            .Select(activity => (Guid?)activity.CustomerId).SingleOrDefaultAsync(cancellationToken);
}
