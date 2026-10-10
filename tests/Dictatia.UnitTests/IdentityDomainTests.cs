using Dictatia.Api.Identity.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class IdentityDomainTests
{
    [Fact]
    public void Instance_can_transition_to_initialized_only_once()
    {
        var instance = new Instance();

        instance.MarkInitialized(DateTime.UtcNow);

        Assert.True(instance.IsInitialized);
        Assert.Throws<InvalidOperationException>(() => instance.MarkInitialized(DateTime.UtcNow));
    }

    [Fact]
    public void Membership_deactivation_is_explicit_and_timestamped()
    {
        var membership = new Membership(Instance.SingletonId, Guid.NewGuid(), WorkspaceRole.ADMIN, DateTime.UtcNow);

        membership.Deactivate(DateTime.UtcNow);

        Assert.False(membership.IsActive);
        Assert.NotNull(membership.DeactivatedAtUtc);
    }
}
