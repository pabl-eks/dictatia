using Dictatia.Api.Identity.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class IntegrationDomainTests
{
    [Fact]
    public void Integration_starts_active_and_deactivation_is_terminal_and_idempotent()
    {
        var now = DateTime.UtcNow;
        var integration = new Integration(
            "erp-production",
            "ERP production",
            Guid.NewGuid(),
            now,
            "integration-key-123456",
            "fingerprint");

        Assert.True(integration.IsActive);
        Assert.Equal(Integration.ActiveStatus, integration.GetStatus());
        Assert.True(integration.Deactivate(now.AddMinutes(1), Guid.NewGuid()));
        var deactivatedAt = integration.DeactivatedAtUtc;
        var concurrencyToken = integration.ConcurrencyToken;

        Assert.False(integration.IsActive);
        Assert.Equal(Integration.DeactivatedStatus, integration.GetStatus());
        Assert.False(integration.Deactivate(now.AddMinutes(2), Guid.NewGuid()));
        Assert.Equal(deactivatedAt, integration.DeactivatedAtUtc);
        Assert.Equal(concurrencyToken, integration.ConcurrencyToken);
    }

    [Fact]
    public void Credential_status_is_derived_from_revocation_and_expiration()
    {
        var now = DateTime.UtcNow;
        var credential = CreateCredential(now, expiresInDays: 1);

        Assert.Equal(IntegrationCredential.ActiveStatus, credential.GetStatus(now));
        Assert.Equal(IntegrationCredential.ExpiredStatus, credential.GetStatus(now.AddDays(1)));

        var revoked = CreateCredential(now, expiresInDays: 1);
        Assert.True(revoked.Revoke(now.AddMinutes(1), Guid.NewGuid()));
        var revokedAt = revoked.RevokedAtUtc;
        var concurrencyToken = revoked.ConcurrencyToken;

        Assert.Equal(IntegrationCredential.RevokedStatus, revoked.GetStatus(now));
        Assert.False(revoked.Revoke(now.AddMinutes(2), Guid.NewGuid()));
        Assert.Equal(revokedAt, revoked.RevokedAtUtc);
        Assert.Equal(concurrencyToken, revoked.ConcurrencyToken);
    }

    [Fact]
    public void Credential_rejects_lifetime_outside_the_approved_bounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateCredential(DateTime.UtcNow, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateCredential(DateTime.UtcNow, 1_826));
    }

    [Fact]
    public void Credential_copies_secret_hash_and_deduplicates_permissions()
    {
        var hash = new byte[32];
        var credential = new IntegrationCredential(
            Guid.NewGuid(),
            "Reporting key",
            "key-123",
            hash,
            ["integration.self.read", "integration.self.read"],
            DateTime.UtcNow,
            IntegrationCredential.DefaultLifetimeDays,
            Guid.NewGuid(),
            "credential-key-123456",
            "fingerprint");

        hash[0] = 255;

        Assert.Equal(0, credential.SecretHash[0]);
        Assert.Single(credential.Permissions);
        Assert.Equal("integration.self.read", credential.Permissions[0]);
    }

    [Fact]
    public void Credential_idempotency_operation_is_explicitly_scoped()
    {
        var defaultCredential = CreateCredential(DateTime.UtcNow, expiresInDays: 1);
        var bootstrapCredential = new IntegrationCredential(
            defaultCredential.IntegrationId,
            "Bootstrap key",
            "bootstrap-key",
            new byte[32],
            ["integration.self.read"],
            DateTime.UtcNow,
            1,
            Guid.NewGuid(),
            "same-key-123456",
            "fingerprint",
            creationOperation: IntegrationCredential.IntegrationCreationOperation);

        Assert.Equal(IntegrationCredential.CredentialCreationOperation, defaultCredential.CreationOperation);
        Assert.Equal(IntegrationCredential.IntegrationCreationOperation, bootstrapCredential.CreationOperation);
    }

    private static IntegrationCredential CreateCredential(DateTime createdAtUtc, int expiresInDays) =>
        new(
            Guid.NewGuid(),
            "Credential",
            "key-123",
            new byte[32],
            ["integration.self.read"],
            createdAtUtc,
            expiresInDays,
            Guid.NewGuid(),
            "credential-key-123456",
            "fingerprint");
}
