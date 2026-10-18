using Dictatia.Api.Customers.Application;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Contacts.Application;

public sealed class ContactReferenceChecker(DictatiaDbContext db) : ICustomerContactReferenceChecker
{
    public Task<bool> HasContactsAsync(Guid customerId, CancellationToken cancellationToken) =>
        db.Contacts.AsNoTracking().AnyAsync(contact => contact.CustomerId == customerId, cancellationToken);
}

public sealed class ActivityContactReferenceChecker(DictatiaDbContext db) : IActivityContactReferenceChecker
{
    public async Task<IReadOnlySet<Guid>> GetOwnedContactIdsAsync(Guid customerId, IReadOnlyCollection<Guid> contactIds, CancellationToken cancellationToken)
    {
        if (contactIds.Count == 0) return new HashSet<Guid>();
        var ids = await db.Contacts.AsNoTracking()
            .Where(contact => contact.CustomerId == customerId && contactIds.Contains(contact.Id))
            .Select(contact => contact.Id)
            .ToListAsync(cancellationToken);
        return ids.ToHashSet();
    }
}
