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
    public void Invitation_rate_limits_allow_normal_onboarding_and_still_bound_admin_and_ip_buckets()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 });
        var limiter = new AuthRateLimiter(cache);

        for (var attempt = 0; attempt < 30; attempt++)
        {
            Assert.True(limiter.TryConsume("invitation-create", "127.0.0.1", "admin-1", ipLimit: 100, identityLimit: 30).Allowed);
        }

        var adminLimit = limiter.TryConsume("invitation-create", "127.0.0.1", "admin-1", ipLimit: 100, identityLimit: 30);
        Assert.False(adminLimit.Allowed);
        Assert.True(adminLimit.RetryAfterSeconds > 0);
        Assert.True(limiter.TryConsume("invitation-create", "127.0.0.1", "admin-2", ipLimit: 100, identityLimit: 30).Allowed);

        for (var attempt = 0; attempt < 69; attempt++)
        {
            Assert.True(limiter.TryConsume("invitation-create", "127.0.0.1", $"admin-{attempt + 3}", ipLimit: 100, identityLimit: 30).Allowed);
        }

        var ipLimit = limiter.TryConsume("invitation-create", "127.0.0.1", "admin-ip-limit", ipLimit: 100, identityLimit: 30);
        Assert.False(ipLimit.Allowed);
        Assert.True(ipLimit.RetryAfterSeconds > 0);
        Assert.True(limiter.TryConsume("invitation-resend", "127.0.0.1", "admin-1", ipLimit: 100, identityLimit: 30).Allowed);
    }

    [Fact]
    public void Otp_request_quotas_allow_retries_but_keep_email_and_ip_abuse_buckets()
    {
        var options = new EmailVerificationOptions();

        using var emailCache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 });
        var emailLimiter = new AuthRateLimiter(emailCache);
        for (var attempt = 0; attempt < options.RequestEmailLimit; attempt++)
        {
            Assert.True(emailLimiter.TryConsume("otp-request", "127.0.0.1", "member@example.com", options.RequestIpLimit, options.RequestEmailLimit).Allowed);
        }

        var emailLimit = emailLimiter.TryConsume("otp-request", "127.0.0.1", "member@example.com", options.RequestIpLimit, options.RequestEmailLimit);
        Assert.False(emailLimit.Allowed);
        Assert.True(emailLimit.RetryAfterSeconds > 0);

        using var ipCache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 });
        var ipLimiter = new AuthRateLimiter(ipCache);
        for (var attempt = 0; attempt < options.RequestIpLimit; attempt++)
        {
            Assert.True(ipLimiter.TryConsume("otp-request", "127.0.0.1", $"member-{attempt}@example.com", options.RequestIpLimit, options.RequestEmailLimit).Allowed);
        }

        var ipLimit = ipLimiter.TryConsume("otp-request", "127.0.0.1", "last@example.com", options.RequestIpLimit, options.RequestEmailLimit);
        Assert.False(ipLimit.Allowed);
        Assert.True(ipLimit.RetryAfterSeconds > 0);
        Assert.True(ipLimiter.TryConsume("otp-request", "127.0.0.2", "member@example.com", options.RequestIpLimit, options.RequestEmailLimit).Allowed);
    }
}
