using Dictatia.Api.Identity.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class IdentityDomainTests
{
    [Theory]
    [InlineData("en", true)]
    [InlineData("es-ES", true)]
    [InlineData("es", false)]
    [InlineData("fr-FR", false)]
    [InlineData(null, false)]
    public void Only_supported_language_tags_are_accepted(string? language, bool expected)
    {
        Assert.Equal(expected, SupportedLanguage.IsSupported(language));
        Assert.Equal(expected ? language : "en", SupportedLanguage.OrEnglish(language));
    }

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

    [Fact]
    public void Membership_reactivation_clears_deactivation_marker()
    {
        var membership = new Membership(Instance.SingletonId, Guid.NewGuid(), WorkspaceRole.MEMBER, DateTime.UtcNow);
        membership.Deactivate(DateTime.UtcNow);

        membership.Activate();

        Assert.True(membership.IsActive);
        Assert.Null(membership.DeactivatedAtUtc);
    }

    [Fact]
    public void Invitation_expires_and_can_be_closed_without_a_persisted_status()
    {
        var now = DateTime.UtcNow;
        var invitation = new Invitation("member@example.com", "MEMBER@EXAMPLE.COM", Guid.NewGuid(), now.AddDays(-2), now.AddDays(-1), "idempotency-key-1234", "fingerprint");

        invitation.CloseIfExpired(now);

        Assert.False(invitation.IsOpen(now));
        Assert.NotNull(invitation.ClosedAtUtc);
        Assert.Null(invitation.RevokedAtUtc);
        Assert.Null(invitation.ConsumedAtUtc);
    }

    [Fact]
    public void Otp_challenge_counts_failed_attempts_and_cannot_exceed_the_limit()
    {
        var now = DateTime.UtcNow;
        var challenge = new OtpChallenge(Guid.NewGuid(), new byte[32], now, now.AddMinutes(15));
        challenge.MarkSent(now);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.True(challenge.RegisterFailedAttempt(now.AddSeconds(attempt + 1), 5));
        }

        Assert.False(challenge.RegisterFailedAttempt(now.AddMinutes(1), 5));
        Assert.Equal(5, challenge.FailedAttemptCount);
    }

    [Fact]
    public void A_consumed_otp_challenge_is_not_usable_again()
    {
        var now = DateTime.UtcNow;
        var challenge = new OtpChallenge(Guid.NewGuid(), new byte[32], now, now.AddMinutes(15));
        challenge.MarkSent(now);
        challenge.Consume(now.AddSeconds(1), 5);

        Assert.False(challenge.IsUsable(now.AddSeconds(2), 5));
    }
}
