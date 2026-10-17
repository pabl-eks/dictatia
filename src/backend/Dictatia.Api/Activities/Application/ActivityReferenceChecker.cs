using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Activities.Application;

public sealed class ActivityReferenceChecker(DictatiaDbContext db) : ICustomerActivityReferenceChecker, IContactActivityReferenceChecker
{
    public Task<bool> HasActivitiesAsync(Guid customerId, CancellationToken cancellationToken) =>
        db.Activities.AsNoTracking().AnyAsync(activity => activity.CustomerId == customerId, cancellationToken);

    Task<bool> IContactActivityReferenceChecker.HasActivitiesAsync(Guid contactId, CancellationToken cancellationToken) =>
        db.ActivityContacts.AsNoTracking().AnyAsync(link => link.ContactId == contactId, cancellationToken);
}
