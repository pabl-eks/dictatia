using System.Security.Cryptography;
using Dictatia.Api.Identity.Application;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class InvitationSecurityTests
{
    [Fact]
    public void Otp_digest_is_bound_to_invitation_and_challenge()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var invitationId = Guid.NewGuid();
        var challengeId = Guid.NewGuid();

        var digest = InvitationCryptoService.ComputeDigest(key, invitationId, challengeId, "123456");
        var same = InvitationCryptoService.ComputeDigest(key, invitationId, challengeId, "123456");
        var differentCode = InvitationCryptoService.ComputeDigest(key, invitationId, challengeId, "654321");
        var differentChallenge = InvitationCryptoService.ComputeDigest(key, invitationId, Guid.NewGuid(), "123456");

        Assert.True(InvitationCryptoService.Matches(digest, same));
        Assert.False(InvitationCryptoService.Matches(digest, differentCode));
        Assert.False(InvitationCryptoService.Matches(digest, differentChallenge));
    }
}
