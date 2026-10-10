using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Application;

public sealed class InstanceStateService(DictatiaDbContext db)
{
    public async Task<bool> IsBootstrapAvailableAsync(CancellationToken cancellationToken)
    {
        var instance = await db.Instances.AsNoTracking().SingleAsync(cancellationToken);
        return !instance.IsInitialized;
    }
}
