using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Collections.Concurrent;
using System.Data.Common;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.HttpOverrides;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class IntegrationCredentialIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Admin_can_create_and_verify_a_technical_credential_without_cookie_fallback()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        const string idempotencyKey = "integration-create-123456";
        var create = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/integrations",
            await GetCsrfAsync(admin),
            new
            {
                identifier = "erp-production",
                name = "ERP production",
                credentialName = "ERP API key",
                permissions = new[] { "integration.self.read" },
                expiresInDays = 365
            },
            ("Idempotency-Key", idempotencyKey));

        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>();
        Assert.NotNull(created?.Secret);
        Assert.StartsWith("dtia_", created!.Secret, StringComparison.Ordinal);

        using var technical = factory.CreateClient();
        technical.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.Secret);
        var self = await technical.GetAsync("/api/v1/integrations/self");
        Assert.Equal(HttpStatusCode.OK, self.StatusCode);

        using var languageUpdate = new HttpRequestMessage(HttpMethod.Put, "/api/v1/auth/preferred-language")
        {
            Content = JsonContent.Create(new { preferredLanguage = "es-ES" })
        };
        var integrationLanguageUpdate = await technical.SendAsync(languageUpdate);
        Assert.Equal(HttpStatusCode.Forbidden, integrationLanguageUpdate.StatusCode);
        Assert.Contains("forbidden", await integrationLanguageUpdate.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var technicalLogout = await PostWithHeadersAsync(
            technical,
            "/api/v1/auth/logout",
            await GetCsrfAsync(technical),
            new { });
        Assert.Equal(HttpStatusCode.Forbidden, technicalLogout.StatusCode);

        var cookieSelf = await admin.GetAsync("/api/v1/integrations/self");
        Assert.Equal(HttpStatusCode.Unauthorized, cookieSelf.StatusCode);

        using var invalidBearerWithCookie = factory.CreateClient();
        invalidBearerWithCookie.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "dtia_invalid.invalid");
        var invalid = await invalidBearerWithCookie.GetAsync("/api/v1/integrations/self");
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        Assert.Equal("application/problem+json", invalid.Content.Headers.ContentType?.MediaType);
        var invalidBody = await invalid.Content.ReadAsStringAsync();
        Assert.Contains("\"code\":\"unauthorized\"", invalidBody, StringComparison.Ordinal);
        Assert.DoesNotContain("dtia_invalid.invalid", invalidBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Replaying_creation_returns_metadata_without_exposing_the_secret_again()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        const string key = "integration-replay-123456";
        var body = new
        {
            identifier = "reporting",
            name = "Reporting",
            credentialName = "Reporting key",
            permissions = new[] { "integration.self.read" },
            expiresInDays = 365
        };

        var first = await PostWithHeadersAsync(admin, "/api/v1/admin/integrations", await GetCsrfAsync(admin), body, ("Idempotency-Key", key));
        var replay = await PostWithHeadersAsync(admin, "/api/v1/admin/integrations", await GetCsrfAsync(admin), body, ("Idempotency-Key", key));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Null((await replay.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>())!.Secret);
    }

    [Fact]
    public async Task Deactivation_invalidates_existing_credentials_for_new_requests()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var create = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/integrations",
            await GetCsrfAsync(admin),
            new
            {
                identifier = "erp-test",
                name = "ERP test",
                credentialName = "Test key",
                permissions = new[] { "integration.self.read" },
                expiresInDays = 365
            },
            ("Idempotency-Key", "integration-deactivate-1234"));
        var created = await create.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>();
        Assert.NotNull(created?.Secret);

        var deactivated = await PostWithHeadersAsync(
            admin,
            $"/api/v1/admin/integrations/{created!.Integration.Id}/deactivate",
            await GetCsrfAsync(admin),
            new { });
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);

        using var technical = factory.CreateClient();
        technical.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.Secret);
        var response = await technical.GetAsync("/api/v1/integrations/self");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("\"code\":\"unauthorized\"", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Expired_and_revoked_credentials_return_the_same_generic_problem_details()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var create = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/integrations",
            await GetCsrfAsync(admin),
            new
            {
                identifier = "lifecycle-errors",
                name = "Lifecycle errors",
                credentialName = "Initial key",
                permissions = new[] { "integration.self.read" },
                expiresInDays = 365
            },
            ("Idempotency-Key", "lifecycle-initial-key-123456"));
        var initial = (await create.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>())!;
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        var additional = await PostWithHeadersAsync(
            admin,
            $"/api/v1/admin/integrations/{initial!.Integration.Id:D}/credentials",
            await GetCsrfAsync(admin),
            new
            {
                credentialName = "Revoked key",
                permissions = new[] { "integration.self.read" },
                expiresInDays = 365
            },
            ("Idempotency-Key", "lifecycle-revoked-key-123456"));
        var revoked = await additional.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>();
        Assert.Equal(HttpStatusCode.Created, additional.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var credentialId = initial.Credential.Id;
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE dictatia.\"IntegrationCredentials\" SET \"ExpiresAtUtc\" = {DateTime.UtcNow.AddMinutes(-1)} WHERE \"Id\" = {credentialId}");
        }

        using var expiredClient = factory.CreateClient();
        expiredClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", initial.Secret);
        var expiredResponse = await expiredClient.GetAsync("/api/v1/integrations/self");
        Assert.Equal(HttpStatusCode.Unauthorized, expiredResponse.StatusCode);
        Assert.Equal("application/problem+json", expiredResponse.Content.Headers.ContentType?.MediaType);
        var expiredBody = await expiredResponse.Content.ReadAsStringAsync();
        Assert.Contains("\"code\":\"unauthorized\"", expiredBody, StringComparison.Ordinal);
        Assert.DoesNotContain(initial.Secret!, expiredBody, StringComparison.Ordinal);

        var revoke = await PostWithHeadersAsync(
            admin,
            $"/api/v1/admin/integrations/{initial.Integration.Id:D}/credentials/{revoked!.Credential.Id:D}/revoke",
            await GetCsrfAsync(admin),
            new { });
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);

        using var revokedClient = factory.CreateClient();
        revokedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", revoked.Secret);
        var revokedResponse = await revokedClient.GetAsync("/api/v1/integrations/self");
        Assert.Equal(HttpStatusCode.Unauthorized, revokedResponse.StatusCode);
        Assert.Equal("application/problem+json", revokedResponse.Content.Headers.ContentType?.MediaType);
        var revokedBody = await revokedResponse.Content.ReadAsStringAsync();
        Assert.Contains("\"code\":\"unauthorized\"", revokedBody, StringComparison.Ordinal);
        Assert.DoesNotContain(revoked.Secret!, revokedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bootstrap_and_additional_credential_use_separate_idempotency_operations()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        const string key = "same-operation-key-123456";
        var create = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/integrations",
            await GetCsrfAsync(admin),
            new
            {
                identifier = "shared-key-scope",
                name = "Shared key scope",
                credentialName = "Bootstrap key",
                permissions = new[] { "integration.self.read" },
                expiresInDays = 365
            },
            ("Idempotency-Key", key));
        var created = await create.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>();
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        Assert.NotNull(created?.Integration);

        var additionalBody = new
        {
            credentialName = "Additional key",
            permissions = new[] { "integration.self.read" },
            expiresInDays = 365
        };
        var additional = await PostWithHeadersAsync(
            admin,
            $"/api/v1/admin/integrations/{created!.Integration.Id:D}/credentials",
            await GetCsrfAsync(admin),
            additionalBody,
            ("Idempotency-Key", key));
        var replay = await PostWithHeadersAsync(
            admin,
            $"/api/v1/admin/integrations/{created.Integration.Id:D}/credentials",
            await GetCsrfAsync(admin),
            additionalBody,
            ("Idempotency-Key", key));

        Assert.Equal(HttpStatusCode.Created, additional.StatusCode);
        Assert.NotNull((await additional.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>())!.Secret);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Null((await replay.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>())!.Secret);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(2, await db.IntegrationCredentials.CountAsync(item => item.IntegrationId == created.Integration.Id));
    }

    [Fact]
    public async Task Concurrent_replays_of_the_same_credential_creation_persist_one_credential_and_expose_one_secret()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var create = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/integrations",
            await GetCsrfAsync(admin),
            new
            {
                identifier = "concurrent-replay",
                name = "Concurrent replay",
                credentialName = "Initial key",
                permissions = new[] { "integration.self.read" },
                expiresInDays = 365
            },
            ("Idempotency-Key", "concurrent-replay-initial-123456"));
        var created = await create.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>();
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        Guid adminId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            adminId = (await db.Users.SingleAsync(user => user.Email == "admin@example.com")).Id;
        }

        var attempts = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            using var scope = factory.Services.CreateScope();
            var integrations = scope.ServiceProvider.GetRequiredService<IntegrationService>();
            return await integrations.CreateCredentialAsync(
                adminId,
                created!.Integration.Id,
                "Concurrent key",
                ["integration.self.read"],
                365,
                "concurrent-replay-key-123456",
                CancellationToken.None);
        })).ToArray();

        var results = await Task.WhenAll(attempts);

        Assert.All(results, result => Assert.Equal(IntegrationCredentialCreationKind.Created, result.Kind));
        Assert.Single(results, result => !result.Replayed && result.Secret is not null);
        Assert.Single(results, result => result.Replayed && result.Secret is null);
        Assert.NotEqual(results[0].Secret, results[1].Secret);

        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(2, await verifyDb.IntegrationCredentials.CountAsync(item => item.IntegrationId == created!.Integration.Id));
    }

    [Fact]
    public async Task Credential_creation_commits_before_concurrent_deactivation_and_leaves_the_new_credential_unusable()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var create = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/integrations",
            await GetCsrfAsync(admin),
            new
            {
                identifier = "reverse-race",
                name = "Reverse race",
                credentialName = "Initial key",
                permissions = new[] { "integration.self.read" },
                expiresInDays = 365
            },
            ("Idempotency-Key", "reverse-race-initial-123456"));
        var initial = (await create.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>())!;
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        Guid adminId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            adminId = (await db.Users.SingleAsync(user => user.Email == "admin@example.com")).Id;
        }

        var lockInterceptor = new ParentLockRaceInterceptor();
        await using var creationDb = CreateDbContext(lockInterceptor);
        var creationService = new IntegrationService(creationDb, new IntegrationCredentialSecretService());
        var creationTask = Task.Run(() => creationService.CreateCredentialAsync(
            adminId,
            initial!.Integration.Id,
            "Created before deactivation",
            ["integration.self.read"],
            365,
            "reverse-race-credential-123456",
            CancellationToken.None));

        Task<IntegrationMutationResult>? deactivationTask = null;
        try
        {
            await lockInterceptor.ParentLockAcquired.WaitAsync(TimeSpan.FromSeconds(10));

            await using var deactivationDb = CreateDbContext(lockInterceptor);
            var deactivationService = new IntegrationService(deactivationDb, new IntegrationCredentialSecretService());
            deactivationTask = Task.Run(() => deactivationService.DeactivateAsync(
                initial.Integration.Id,
                adminId,
                CancellationToken.None));

            await lockInterceptor.DeactivationLockAttempted.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(deactivationTask.IsCompleted);

            lockInterceptor.ReleaseCreation();
            var createdCredential = await creationTask;
            var deactivated = await deactivationTask;

            Assert.Equal(IntegrationCredentialCreationKind.Created, createdCredential.Kind);
            Assert.False(createdCredential.Replayed);
            Assert.NotNull(createdCredential.Secret);
            Assert.Equal(IntegrationMutationKind.Success, deactivated.Kind);

            using var verifyScope = factory.Services.CreateScope();
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var integration = await verifyDb.Integrations.SingleAsync(item => item.Id == initial.Integration.Id);
            Assert.False(integration.IsActive);
            Assert.Equal(2, await verifyDb.IntegrationCredentials.CountAsync(item => item.IntegrationId == integration.Id));

            using var technical = factory.CreateClient();
            technical.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", createdCredential.Secret);
            var self = await technical.GetAsync("/api/v1/integrations/self");
            Assert.Equal(HttpStatusCode.Unauthorized, self.StatusCode);
            Assert.Equal("application/problem+json", self.Content.Headers.ContentType?.MediaType);
            var body = await self.Content.ReadAsStringAsync();
            Assert.Contains("\"code\":\"unauthorized\"", body, StringComparison.Ordinal);
            Assert.DoesNotContain(createdCredential.Secret, body, StringComparison.Ordinal);
        }
        finally
        {
            lockInterceptor.ReleaseCreation();
            if (!creationTask.IsCompleted)
            {
                await creationTask;
            }

            if (deactivationTask is not null && !deactivationTask.IsCompleted)
            {
                await deactivationTask;
            }
        }
    }

    [Fact]
    public async Task Technical_credential_rate_limit_returns_problem_details_after_sixty_requests_without_secret_leak()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var create = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/integrations",
            await GetCsrfAsync(admin),
            new
            {
                identifier = "technical-credential-limit",
                name = "Technical credential limit",
                credentialName = "Technical key",
                permissions = new[] { "integration.self.read" },
                expiresInDays = 365
            },
            ("Idempotency-Key", "technical-credential-limit-123456"));
        var created = await create.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>();
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        Assert.NotNull(created?.Secret);

        using var technical = factory.CreateClient();
        technical.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.Secret);
        for (var attempt = 0; attempt < 60; attempt++)
        {
            using var allowed = await technical.GetAsync("/api/v1/integrations/self");
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var limited = await technical.GetAsync("/api/v1/integrations/self");
        await AssertTechnicalRateLimitResponseAsync(limited, created.Secret);
    }

    [Fact]
    public async Task Technical_source_ip_rate_limit_returns_problem_details_after_one_hundred_twenty_requests()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        for (var attempt = 0; attempt < 120; attempt++)
        {
            using var unauthorized = await SendTechnicalRequestAsync(client, "dtia_invalid.invalid");
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        }

        using var limited = await SendTechnicalRequestAsync(client, "dtia_invalid.invalid");
        await AssertTechnicalRateLimitResponseAsync(limited, "dtia_invalid.invalid");
    }

    [Fact]
    public async Task Trusted_forwarded_proxy_buckets_technical_requests_by_each_forwarded_client_ip()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory(new Dictionary<string, string?>
        {
            ["ForwardedHeaders:KnownNetworks:0"] = "127.0.0.0/8",
            ["ForwardedHeaders:KnownNetworks:1"] = "::1/128"
        });
        Assert.NotEmpty(factory.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value.KnownIPNetworks);
        for (var attempt = 0; attempt < 120; attempt++)
        {
            var response = await SendTechnicalRequestAsync(factory.Server, "dtia_invalid.invalid", "198.51.100.10");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var independentClient = await SendTechnicalRequestAsync(factory.Server, "dtia_invalid.invalid", "198.51.100.11");
        Assert.Equal(HttpStatusCode.Unauthorized, independentClient.StatusCode);

        var limited = await SendTechnicalRequestAsync(factory.Server, "dtia_invalid.invalid", "198.51.100.10");
        await AssertTechnicalRateLimitResponseAsync(limited, "dtia_invalid.invalid");
    }

    [Fact]
    public async Task Forged_forwarded_for_from_an_untrusted_source_cannot_evade_the_source_ip_limit()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        var options = factory.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
        Assert.Empty(options.KnownProxies);
        Assert.Empty(options.KnownIPNetworks);

        for (var attempt = 0; attempt < 120; attempt++)
        {
            var response = await SendTechnicalRequestAsync(factory.Server, "dtia_invalid.invalid", $"198.51.100.{attempt % 2 + 10}", IPAddress.Parse("10.0.0.5"));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var limited = await SendTechnicalRequestAsync(factory.Server, "dtia_invalid.invalid", "198.51.100.99", IPAddress.Parse("10.0.0.5"));
        await AssertTechnicalRateLimitResponseAsync(limited, "dtia_invalid.invalid");
    }

    [Fact]
    public async Task Default_forwarded_header_configuration_uses_the_actual_remote_ip()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();

        for (var attempt = 0; attempt < 120; attempt++)
        {
            var response = await SendTechnicalRequestAsync(factory.Server, "dtia_invalid.invalid", remoteIp: IPAddress.Parse("10.0.0.5"));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var forged = await SendTechnicalRequestAsync(factory.Server, "dtia_invalid.invalid", "203.0.113.200", IPAddress.Parse("10.0.0.5"));
        await AssertTechnicalRateLimitResponseAsync(forged, "dtia_invalid.invalid");
    }

    [Fact]
    public async Task Credential_creation_waits_for_postgres_parent_lock_before_checking_deactivation()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var create = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/integrations",
            await GetCsrfAsync(admin),
            new
            {
                identifier = "locking-test",
                name = "Locking test",
                credentialName = "Initial key",
                permissions = new[] { "integration.self.read" },
                expiresInDays = 365
            },
            ("Idempotency-Key", "locking-test-key-123456"));
        var created = await create.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>();
        Assert.NotNull(created?.Integration);

        Guid adminId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            adminId = (await db.Users.SingleAsync(user => user.Email == "admin@example.com")).Id;
        }

        await using var connection = new NpgsqlConnection(postgres.Container.GetConnectionString());
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var lockCommand = connection.CreateCommand())
        {
            lockCommand.Transaction = transaction;
            lockCommand.CommandText = "SELECT \"Id\" FROM dictatia.\"Integrations\" WHERE \"Id\" = @id FOR UPDATE";
            lockCommand.Parameters.AddWithValue("id", created!.Integration.Id);
            Assert.Equal(created.Integration.Id, (Guid)(await lockCommand.ExecuteScalarAsync())!);
        }

        await using (var deactivateCommand = connection.CreateCommand())
        {
            deactivateCommand.Transaction = transaction;
            deactivateCommand.CommandText = "UPDATE dictatia.\"Integrations\" SET \"DeactivatedAtUtc\" = @now, \"DeactivatedByUserId\" = @admin WHERE \"Id\" = @id";
            deactivateCommand.Parameters.AddWithValue("now", DateTime.UtcNow);
            deactivateCommand.Parameters.AddWithValue("admin", adminId);
            deactivateCommand.Parameters.AddWithValue("id", created!.Integration.Id);
            Assert.Equal(1, await deactivateCommand.ExecuteNonQueryAsync());
        }

        var creationTask = Task.Run(async () =>
        {
            using var scope = factory.Services.CreateScope();
            var integrations = scope.ServiceProvider.GetRequiredService<IntegrationService>();
            return await integrations.CreateCredentialAsync(
                adminId,
                created.Integration.Id,
                "Racing key",
                ["integration.self.read"],
                365,
                "racing-key-123456",
                CancellationToken.None);
        });

        var completed = await Task.WhenAny(creationTask, Task.Delay(TimeSpan.FromMilliseconds(400)));
        Assert.NotSame(creationTask, completed);
        await transaction.CommitAsync();

        var result = await creationTask;
        Assert.Equal(IntegrationCredentialCreationKind.Conflict, result.Kind);
        Assert.Null(result.Secret);

        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var integration = await verifyDb.Integrations.SingleAsync(item => item.Id == created.Integration.Id);
        Assert.False(integration.IsActive);
        Assert.Single(await verifyDb.IntegrationCredentials.Where(item => item.IntegrationId == integration.Id).ToArrayAsync());
    }

    [Fact]
    public async Task Administrative_integration_list_is_rate_limited_with_problem_details()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var create = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/integrations",
            await GetCsrfAsync(admin),
            new
            {
                identifier = "list-rate-limit",
                name = "List rate limit",
                credentialName = "List key",
                permissions = new[] { "integration.self.read" },
                expiresInDays = 365
            },
            ("Idempotency-Key", "list-rate-limit-key-123456"));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        HttpResponseMessage? limited = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            limited = await admin.GetAsync("/api/v1/admin/integrations");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, limited!.StatusCode);
        Assert.Equal("application/problem+json", limited.Content.Headers.ContentType?.MediaType);
        Assert.True(limited.Headers.TryGetValues("Retry-After", out var values));
        Assert.True(int.TryParse(values.Single(), out var retryAfter) && retryAfter > 0);
        Assert.Contains("\"code\":\"rate_limited\"", await limited.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Administrative_credential_list_is_rate_limited_with_problem_details()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var create = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/integrations",
            await GetCsrfAsync(admin),
            new
            {
                identifier = "credential-list-rate-limit",
                name = "Credential list rate limit",
                credentialName = "List key",
                permissions = new[] { "integration.self.read" },
                expiresInDays = 365
            },
            ("Idempotency-Key", "credential-list-rate-limit-key-123456"));
        var created = await create.Content.ReadFromJsonAsync<IntegrationCredentialSecretResponse>();
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        HttpResponseMessage? limited = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            limited = await admin.GetAsync($"/api/v1/admin/integrations/{created!.Integration.Id:D}/credentials");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, limited!.StatusCode);
        Assert.Equal("application/problem+json", limited.Content.Headers.ContentType?.MediaType);
        Assert.True(limited.Headers.TryGetValues("Retry-After", out var values));
        Assert.True(int.TryParse(values.Single(), out var retryAfter) && retryAfter > 0);
        Assert.Contains("\"code\":\"rate_limited\"", await limited.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Forwarded_headers_are_not_trusted_without_explicit_proxy_configuration()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        var options = factory.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
        Assert.Empty(options.KnownProxies);
        Assert.Empty(options.KnownIPNetworks);

        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.10");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private WebApplicationFactory<Program> CreateFactory(IReadOnlyDictionary<string, string?>? extraConfiguration = null) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
                ["Database:ApplyMigrations"] = "true",
                ["Smtp:Enabled"] = "false",
                ["Email:FromAddress"] = "noreply@example.test",
                ["PublicAppUrl"] = "http://localhost:5173",
                ["DataProtection:KeyDirectory"] = Path.Combine(Path.GetTempPath(), "dictatia-tests", Guid.NewGuid().ToString("N"))
            };
            if (extraConfiguration is not null)
            {
                foreach (var pair in extraConfiguration)
                {
                    settings[pair.Key] = pair.Value;
                }
            }

            configuration.AddInMemoryCollection(settings);
        });
    });

    private DictatiaDbContext CreateDbContext(DbCommandInterceptor interceptor)
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql(
                postgres.Container.GetConnectionString(),
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "dictatia"))
            .AddInterceptors(interceptor)
            .Options;
        return new DictatiaDbContext(options);
    }

    private static async Task<HttpResponseMessage> SendTechnicalRequestAsync(HttpClient client, string token, string? forwardedFor = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/integrations/self");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (forwardedFor is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
        }

        return await client.SendAsync(request);
    }

    private static async Task<TestServerTechnicalResponse> SendTechnicalRequestAsync(
        TestServer server,
        string token,
        string? forwardedFor = null,
        IPAddress? remoteIp = null)
    {
        var context = await server.SendAsync(httpContext =>
        {
            httpContext.Connection.RemoteIpAddress = remoteIp ?? IPAddress.Loopback;
            httpContext.Request.Method = HttpMethods.Get;
            httpContext.Request.Path = "/api/v1/integrations/self";
            httpContext.Request.Headers.Authorization = $"Bearer {token}";
            if (forwardedFor is not null)
            {
                httpContext.Request.Headers["X-Forwarded-For"] = forwardedFor;
            }
        });

        using var reader = new StreamReader(context.Response.Body);
        return new TestServerTechnicalResponse(
            (HttpStatusCode)context.Response.StatusCode,
            context.Response.ContentType,
            context.Response.Headers.RetryAfter.ToString(),
            await reader.ReadToEndAsync());
    }

    private static async Task AssertTechnicalRateLimitResponseAsync(HttpResponseMessage response, string secret)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.TryGetValues("Retry-After", out var retryAfterValues));
        Assert.True(int.TryParse(retryAfterValues.Single(), out var retryAfter) && retryAfter > 0);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"code\":\"rate_limited\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, body, StringComparison.Ordinal);
    }

    private static Task AssertTechnicalRateLimitResponseAsync(TestServerTechnicalResponse response, string secret)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.ContentType);
        Assert.True(int.TryParse(response.RetryAfter, out var retryAfter) && retryAfter > 0);
        Assert.Contains("\"code\":\"rate_limited\"", response.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, response.Body, StringComparison.Ordinal);
        return Task.CompletedTask;
    }

    private static async Task BootstrapAsync(HttpClient client)
    {
        var response = await PostWithHeadersAsync(
            client,
            "/api/v1/auth/bootstrap",
            await GetCsrfAsync(client),
            new { email = "admin@example.com", displayName = "First Admin", password = "Password123!" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<string> GetCsrfAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/v1/auth/csrf");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CsrfTokenResponse>())!.Token;
    }

    private static async Task<HttpResponseMessage> PostWithHeadersAsync(
        HttpClient client,
        string path,
        string csrf,
        object body,
        params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        foreach (var header in headers)
        {
            request.Headers.Add(header.Name, header.Value);
        }

        return await client.SendAsync(request);
    }

    private sealed record CsrfTokenResponse(string Token);

    private sealed class ParentLockRaceInterceptor : DbCommandInterceptor
    {
        private readonly TaskCompletionSource<bool> releaseCreation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentDictionary<DbCommand, byte> creationLockCommands = new();
        private int parentLockAttempts;

        private TaskCompletionSource<bool> ParentLockAcquiredSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<bool> DeactivationLockAttemptedSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ReleaseCreation() => releaseCreation.TrySetResult(true);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (IsIntegrationParentLock(command.CommandText))
            {
                var attempt = Interlocked.Increment(ref parentLockAttempts);
                if (attempt == 1)
                {
                    creationLockCommands.TryAdd(command, 0);
                }
                else if (attempt == 2)
                {
                    DeactivationLockAttemptedSource.TrySetResult(true);
                }
            }

            return new ValueTask<InterceptionResult<int>>(result);
        }

        public override async ValueTask<int> NonQueryExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            if (creationLockCommands.TryRemove(command, out _))
            {
                ParentLockAcquiredSource.TrySetResult(true);
                await releaseCreation.Task.WaitAsync(cancellationToken);
            }

            return result;
        }

        private static bool IsIntegrationParentLock(string commandText) =>
            commandText.Contains("\"Integrations\"", StringComparison.OrdinalIgnoreCase) &&
            commandText.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase);

        public Task ParentLockAcquired => ParentLockAcquiredSource.Task;
        public Task DeactivationLockAttempted => DeactivationLockAttemptedSource.Task;
    }

    private sealed record TestServerTechnicalResponse(
        HttpStatusCode StatusCode,
        string? ContentType,
        string RetryAfter,
        string Body);
}
