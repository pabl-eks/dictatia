using Dictatia.Api.Customers.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class CustomerCommercialGroupTests
{
    [Fact]
    public void Customer_can_start_ungrouped_and_assignment_is_part_of_updates()
    {
        var userId = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        var customer = new Customer("Acme", null, null, "ES", null, null, null, null, null, null, DateTime.UtcNow, userId, null);
        var originalToken = customer.ConcurrencyToken;

        Assert.Null(customer.CommercialGroupId);
        customer.ApplyUpdate("Acme", null, null, "ES", null, null, null, null, null, groupId, true, DateTime.UtcNow.AddMinutes(1), userId, null);

        Assert.Equal(groupId, customer.CommercialGroupId);
        Assert.NotEqual(originalToken, customer.ConcurrencyToken);
        customer.ApplyUpdate("Acme", null, null, "ES", null, null, null, null, null, null, true, DateTime.UtcNow.AddMinutes(2), userId, null);
        Assert.Null(customer.CommercialGroupId);
    }
}
