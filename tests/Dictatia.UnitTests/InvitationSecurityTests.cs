using System.Security.Cryptography;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Domain;
using Microsoft.Extensions.Caching.Memory;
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

    [Fact]
    public void Invitation_email_state_keeps_only_the_latest_outcome()
    {
        var now = DateTime.UtcNow;
        var invitation = new Invitation(
            "member@example.com",
            "MEMBER@EXAMPLE.COM",
            Guid.NewGuid(),
            now,
            now.AddDays(30),
            "creation-key-123456",
            "fingerprint");

        Assert.Null(invitation.GetInvitationEmailDeliveryStatus());

        invitation.BeginInvitationEmailAttempt(now, "resend-key-123456");
        Assert.Equal("PENDING", invitation.GetInvitationEmailDeliveryStatus());
        invitation.MarkInvitationEmailSent(now.AddSeconds(1));
        Assert.Equal("SENT", invitation.GetInvitationEmailDeliveryStatus());

        invitation.BeginInvitationEmailAttempt(now.AddSeconds(2), "resend-key-654321");
        Assert.Equal("PENDING", invitation.GetInvitationEmailDeliveryStatus());
        Assert.Null(invitation.InvitationEmailSentAtUtc);
        Assert.Null(invitation.InvitationEmailDeliveryFailedAtUtc);
        Assert.Null(invitation.InvitationEmailFailureCode);
        Assert.Equal("resend-key-654321", invitation.InvitationEmailIdempotencyKey);

        invitation.MarkInvitationEmailDeliveryFailed(now.AddSeconds(3), "smtp_delivery_failed");
        Assert.Equal("FAILED", invitation.GetInvitationEmailDeliveryStatus());
        Assert.Null(invitation.InvitationEmailSentAtUtc);
        Assert.Equal("smtp_delivery_failed", invitation.InvitationEmailFailureCode);
    }

    [Fact]
    public void Invitation_rate_limits_have_separate_admin_and_ip_buckets()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 });
        var limiter = new AuthRateLimiter(cache);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.True(limiter.TryConsume("invitation-create", "127.0.0.1", "admin-1", ipLimit: 20, identityLimit: 5).Allowed);
        }

        Assert.False(limiter.TryConsume("invitation-create", "127.0.0.1", "admin-1", ipLimit: 20, identityLimit: 5).Allowed);

        for (var attempt = 1; attempt <= 15; attempt++)
        {
            Assert.True(limiter.TryConsume("invitation-create", "127.0.0.1", $"admin-{attempt + 1}", ipLimit: 20, identityLimit: 5).Allowed);
        }

        Assert.False(limiter.TryConsume("invitation-create", "127.0.0.1", "admin-21", ipLimit: 20, identityLimit: 5).Allowed);
        Assert.True(limiter.TryConsume("invitation-resend", "127.0.0.1", "admin-1", ipLimit: 20, identityLimit: 5).Allowed);
    }
}
