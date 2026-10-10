using System.Security.Cryptography;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class PasswordRecoverySecurityTests
{
    [Fact]
    public void Recovery_digest_is_domain_separated_from_invitation_digest()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var userId = Guid.NewGuid();
        var challengeId = Guid.NewGuid();
        var invitationId = userId;

        var recovery = InvitationCryptoService.ComputeRecoveryDigest(key, userId, challengeId, "123456");
        var invitation = InvitationCryptoService.ComputeDigest(key, invitationId, challengeId, "123456");

        Assert.False(InvitationCryptoService.Matches(recovery, invitation));
        Assert.True(InvitationCryptoService.Matches(
            recovery,
            InvitationCryptoService.ComputeRecoveryDigest(key, userId, challengeId, "123456")));
    }

    [Fact]
    public void Failed_attempts_are_bounded_and_consumption_is_single_use()
    {
        var challenge = new PasswordRecoveryChallenge(
            Guid.NewGuid(),
            "MEMBER@EXAMPLE.COM",
            new byte[32],
            DateTime.UtcNow,
            DateTime.UtcNow.AddMinutes(15));

        challenge.MarkSent(DateTime.UtcNow);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.True(challenge.RegisterFailedAttempt(DateTime.UtcNow, 5));
        }

        Assert.False(challenge.RegisterFailedAttempt(DateTime.UtcNow, 5));
        Assert.Throws<InvalidOperationException>(() => challenge.Consume(DateTime.UtcNow, 5));
    }
}
