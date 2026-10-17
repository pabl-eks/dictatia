using Dictatia.Api.Customers.Application;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Contacts.Application;

public sealed class ContactReferenceChecker(DictatiaDbContext db) : ICustomerContactReferenceChecker
{
    public Task<bool> HasContactsAsync(Guid customerId, CancellationToken cancellationToken) =>
        db.Contacts.AsNoTracking().AnyAsync(contact => contact.CustomerId == customerId, cancellationToken);
}
