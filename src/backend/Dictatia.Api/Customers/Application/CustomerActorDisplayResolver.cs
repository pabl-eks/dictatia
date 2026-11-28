namespace Dictatia.Api.Customers.Application;

public sealed record CustomerActorDisplay(
    string? CreatedByUserDisplayName,
    string? CreatedByIntegrationName,
    string? UpdatedByUserDisplayName,
    string? UpdatedByIntegrationName);

public sealed record CustomerActorReferences(Guid? CreatedByUserId, Guid? CreatedByIntegrationId,
    Guid? UpdatedByUserId, Guid? UpdatedByIntegrationId);

public interface ICustomerActorDisplayResolver
{
    Task<CustomerActorDisplay> ResolveAsync(CustomerActorReferences customer, CancellationToken cancellationToken);
}
