using Dictatia.Api.Customers.Application;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Recordings.Application;

public sealed class PrivateNoteReferenceChecker(DictatiaDbContext db) : ICustomerPrivateNoteReferenceChecker
{
    public Task<bool> HasPrivateNotesAsync(Guid customerId, CancellationToken cancellationToken) =>
        db.PrivateNotes.AsNoTracking().AnyAsync(note => note.CustomerId == customerId, cancellationToken);
}
