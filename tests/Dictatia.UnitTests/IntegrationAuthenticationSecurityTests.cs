using System.Security.Cryptography;
using System.Security.Claims;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class IntegrationAuthenticationSecurityTests
{
    [Fact]
    public void Generated_credential_has_expected_format_and_hashes_only_secret_material()
    {
        var service = new IntegrationCredentialSecretService();

        var generated = service.Generate();

        Assert.StartsWith("dtia_", generated.Token, StringComparison.Ordinal);
        Assert.Contains('.', generated.Token);
        Assert.Equal(32, generated.SecretHash.Length);
        Assert.True(service.TryParse(generated.Token, out var parsed));
        Assert.Equal(generated.KeyId, parsed.KeyId);
        Assert.Equal(32, parsed.SecretBytes.Length);
        Assert.True(service.VerifyHash(parsed.SecretBytes, generated.SecretHash));
        Assert.False(service.VerifyHash(RandomNumberGenerator.GetBytes(32), generated.SecretHash));
    }

    [Fact]
    public void Malformed_tokens_are_rejected_without_creating_secret_material()
    {
        var service = new IntegrationCredentialSecretService();

        Assert.False(service.TryParse("dtia_unknown", out _));
        Assert.False(service.TryParse("dtia_abc.def.ghi", out _));
        Assert.False(service.TryParse("dtia_abc.%%%%", out _));
        Assert.False(service.TryParse("dtia_abc.AA", out _));
    }

    [Fact]
    public void Technical_limits_use_separate_ip_and_credential_buckets()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 });
        var limiter = new AuthRateLimiter(cache);

        for (var attempt = 0; attempt < 60; attempt++)
        {
            Assert.True(limiter.TryConsumeIntegrationCredential("api", "key-1").Allowed);
        }

        Assert.False(limiter.TryConsumeIntegrationCredential("api", "key-1").Allowed);
        Assert.True(limiter.TryConsumeIntegrationCredential("api", "key-2").Allowed);

        for (var attempt = 0; attempt < 120; attempt++)
        {
            Assert.True(limiter.TryConsumeIntegrationIp("api", "127.0.0.1").Allowed);
        }

        Assert.False(limiter.TryConsumeIntegrationIp("api", "127.0.0.1").Allowed);
    }

    [Fact]
    public void Administrative_limits_allow_normal_admin_activity_and_keep_bounded_identity_and_ip_buckets()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 });
        var limiter = new AuthRateLimiter(cache);

        for (var attempt = 0; attempt < 60; attempt++)
        {
            Assert.True(limiter.TryConsumeAdministrative("integration-management", "127.0.0.1", "admin-1").Allowed);
        }

        var identityLimit = limiter.TryConsumeAdministrative("integration-management", "127.0.0.1", "admin-1");
        Assert.False(identityLimit.Allowed);
        Assert.True(identityLimit.RetryAfterSeconds > 0);
        Assert.True(limiter.TryConsumeAdministrative("integration-management", "127.0.0.1", "admin-2").Allowed);

        for (var attempt = 0; attempt < 139; attempt++)
        {
            Assert.True(limiter.TryConsumeAdministrative("integration-management", "127.0.0.1", $"admin-{attempt + 3}").Allowed);
        }

        var ipLimit = limiter.TryConsumeAdministrative("integration-management", "127.0.0.1", "admin-ip-limit");
        Assert.False(ipLimit.Allowed);
        Assert.True(ipLimit.RetryAfterSeconds > 0);
        Assert.True(limiter.TryConsumeAdministrative("integration-management", "127.0.0.2", "admin-ip-limit").Allowed);
    }

    [Fact]
    public void Any_authorization_header_selects_bearer_and_never_cookie_fallback()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Basic invalid";

        Assert.Equal(
            IntegrationAuthenticationDefaults.AuthenticationScheme,
            IntegrationAuthenticationSchemeSelector.Select(context));
    }

    [Fact]
    public void Customer_permissions_are_explicit_and_independent()
    {
        Assert.Equal("customers.read", IntegrationPermissions.CustomersRead);
        Assert.Equal("customers.write", IntegrationPermissions.CustomersWrite);
        Assert.NotEqual(IntegrationPermissions.CustomersRead, IntegrationPermissions.CustomersWrite);
        Assert.NotEqual(IntegrationPermissions.SelfRead, IntegrationPermissions.CustomersRead);

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(IntegrationAuthenticationDefaults.AuthKindClaim, IntegrationAuthenticationDefaults.IntegrationAuthKind),
            new Claim(IntegrationAuthenticationDefaults.PermissionClaim, IntegrationPermissions.CustomersWrite)
        ], IntegrationAuthenticationDefaults.AuthenticationScheme));
        Assert.True(principal.HasIntegrationPermission(IntegrationPermissions.CustomersWrite));
        Assert.False(principal.HasIntegrationPermission(IntegrationPermissions.CustomersRead));
    }
}
