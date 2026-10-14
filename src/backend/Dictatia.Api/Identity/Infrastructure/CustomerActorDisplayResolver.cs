using Dictatia.Api.Customers.Application;
using Dictatia.Api.Customers.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dictatia.Api.Identity.Infrastructure;

public sealed class CustomerActorDisplayResolver(DictatiaDbContext db) : ICustomerActorDisplayResolver
{
    public async Task<CustomerActorDisplay> ResolveAsync(Customer customer, CancellationToken cancellationToken)
    {
        var userIds = new[] { customer.CreatedByUserId, customer.UpdatedByUserId }.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToArray();
        var integrationIds = new[] { customer.CreatedByIntegrationId, customer.UpdatedByIntegrationId }.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToArray();
        var users = await db.Users.Where(user => userIds.Contains(user.Id)).ToDictionaryAsync(user => user.Id, user => user.DisplayName, cancellationToken);
        var integrations = await db.Integrations.Where(integration => integrationIds.Contains(integration.Id)).ToDictionaryAsync(integration => integration.Id, integration => integration.Name, cancellationToken);
        return new CustomerActorDisplay(
            customer.CreatedByUserId is { } createdUser && users.TryGetValue(createdUser, out var createdUserName) ? createdUserName : null,
            customer.CreatedByIntegrationId is { } createdIntegration && integrations.TryGetValue(createdIntegration, out var createdIntegrationName) ? createdIntegrationName : null,
            customer.UpdatedByUserId is { } updatedUser && users.TryGetValue(updatedUser, out var updatedUserName) ? updatedUserName : null,
            customer.UpdatedByIntegrationId is { } updatedIntegration && integrations.TryGetValue(updatedIntegration, out var updatedIntegrationName) ? updatedIntegrationName : null);
    }
}
