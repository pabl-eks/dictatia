using Dictatia.Api.Customers.Domain;

namespace Dictatia.Api.Customers.Application;

public sealed record CustomerActorDisplay(
    string? CreatedByUserDisplayName,
    string? CreatedByIntegrationName,
    string? UpdatedByUserDisplayName,
    string? UpdatedByIntegrationName);

public interface ICustomerActorDisplayResolver
{
    Task<CustomerActorDisplay> ResolveAsync(Customer customer, CancellationToken cancellationToken);
}
